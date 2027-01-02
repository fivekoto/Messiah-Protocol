using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

namespace Messiah.Core;

/// <summary>
/// Watches the machine through ETW (Windows' own event stream): process starts, file opens/changes,
/// network sends. Turns them into process stories and signals.
/// </summary>
internal sealed partial class EtwMonitor : IDisposable
{
    public const string SessionName = "Messiah-Core";
    /// <summary>The live check uses another name: one with the same name would stop the guard's own.</summary>
    internal string Session = SessionName;

    // IoStatus.Information of a finished create request.
    private const ulong FileSuperseded = 0, FileOpened = 1, FileCreated = 2, FileOverwritten = 3;
    private const int FileDirectoryFile = 0x1, FileDeleteOnClose = 0x1000;

    private readonly SignalBus bus;
    internal SignalBus Bus => bus;
    private readonly Store store;
    private readonly Guard guard;
    private readonly Func<Config> config;
    private readonly object gate = new();
    private readonly Dictionary<int, Proc> live = new();
    private readonly List<Proc> dead = new();
    private readonly Dictionary<ulong, (Proc P, string Path)> pendingCreates = new();
    // "Open, or create if missing": a read only if the file was already there.
    private readonly Dictionary<ulong, (Proc P, string Path, ulong Handle)> pendingOpenIf = new();
    private readonly Dictionary<ulong, (Proc P, string Path, GuardFolder Folder, bool AsFile)> pendingLocked = new();
    // Opened only to be deleted when closed ("del" does it so): there is no separate event for the deletion.
    private readonly Dictionary<ulong, (int Pid, string Path)> pendingDeletes = new();
    private readonly JustMade justMade = new();
    private readonly int ownPid = Environment.ProcessId;
    private TraceEventSession? session;
    private DateTime lastPrune = DateTime.UtcNow;

    public long FileEvents, NetEvents, ProcEvents;

    private readonly Inspector inspector;
    /// <summary>What Windows does on its own, by the hour (for the window's "In the background").</summary>
    public readonly WindowsActivity Activity;
    public readonly Traffic Traffic = new();
    public readonly Load Load = new();
    private readonly AgentFiles agentFiles;
    /// <summary>What AI tools did, by day (for the page "AI tools").</summary>
    public readonly AiWork Work = new();
    // Files opened by an AI tool, until the end of the open tells whether they were there.
    private readonly Dictionary<ulong, (int Pid, string Path, ulong Handle)> pendingWork = new();
    private readonly Dictionary<ulong, (Proc P, string Path, string Folder, ulong Handle)> pendingVisits = new();
    /// <summary>What the allowed programs read in guarded folders.</summary>
    internal readonly GuardVisits Visits = new();

    /// <summary>How long nobody has touched mouse or keyboard, as the window reports it; null when no window reports.</summary>
    public Func<TimeSpan?> Idle { get; set; } = () => null;
    private static readonly TimeSpan Away = TimeSpan.FromMinutes(5);
    /// <summary>The same kind of signal for the same process: at most once in this time.</summary>
    private static readonly TimeSpan Again = TimeSpan.FromHours(1);

    public EtwMonitor(SignalBus bus, Store store, Guard guard, Func<Config> config)
    {
        inspector = new Inspector(bus);
        Activity = new WindowsActivity(store);
        agentFiles = new AgentFiles(bus);
        this.bus = bus;
        this.store = store;
        this.guard = guard;
        this.config = config;
        bus.Raised += (id, s) =>
        {
            foreach (var tool in new[] { Work.Tool(s.Pid), s.AiTool }.OfType<string>().Distinct())
                Work.Raised(tool, id);
        };
    }

    public int Lost
    {
        get { try { return session?.EventsLost ?? 0; } catch { return -1; } }
    }

    /// <summary>Blocks until Stop. Runs on its own thread.</summary>
    public void Run()
    {
        session = new TraceEventSession(Session) { StopOnDispose = true };
        // A private kernel session (Windows 8+): it does not take "NT Kernel Logger" away from other tools.
        session.EnableKernelProvider(
            KernelTraceEventParser.Keywords.Process |
            KernelTraceEventParser.Keywords.Thread |
            KernelTraceEventParser.Keywords.FileIOInit |
            KernelTraceEventParser.Keywords.FileIO |
            KernelTraceEventParser.Keywords.VAMap |
            KernelTraceEventParser.Keywords.NetworkTCPIP);

        var k = session.Source.Kernel;
        k.ProcessStart += OnProcessStart;
        k.ProcessDCStart += OnProcessStart;
        k.ProcessStop += OnProcessStop;
        k.FileIOCreate += OnCreate;
        k.FileIOOperationEnd += OnOpEnd;
        k.FileIORead += d => OnRead(d.FileObject);
        k.FileIOMapFile += d => OnMapped(d.ProcessID, d.FileKey);
        k.FileIOCleanup += d => OnClosed(d.FileObject, d.FileKey);
        k.FileIOWrite += d => OnChange(d.ProcessID, d.FileName, "write");
        k.FileIORename += d => OnChange(d.ProcessID, d.FileName, "rename");
        k.FileIODelete += d => OnChange(d.ProcessID, d.FileName, "delete");
        k.TcpIpSend += d => OnSend(d.ProcessID, d.daddr.ToString(), d.dport, d.size);
        k.TcpIpSendIPV6 += d => OnSend(d.ProcessID, d.daddr.ToString(), d.dport, d.size);
        k.UdpIpSend += d => OnUdp(d.ProcessID, d.daddr, d.dport, d.size);
        k.UdpIpSendIPV6 += d => OnUdp(d.ProcessID, d.daddr, d.dport, d.size);
        k.TcpIpRecv += d => OnReceive(d.ProcessID, d.daddr, null, d.size, d.sport, d.dport);
        k.TcpIpRecvIPV6 += d => OnReceive(d.ProcessID, d.daddr, null, d.size, d.sport, d.dport);
        k.UdpIpRecv += d => OnReceive(d.ProcessID, d.daddr, d.saddr, d.size);
        k.UdpIpRecvIPV6 += d => OnReceive(d.ProcessID, d.daddr, d.saddr, d.size);
        k.TcpIpAccept += d => OnAccept(d.ProcessID, d.daddr.ToString(), d.dport);
        k.TcpIpAcceptIPV6 += d => OnAccept(d.ProcessID, d.daddr.ToString(), d.dport);
        lock (gate)
            contents.Clear();
        try
        {
            // Inside: if Windows refuses the thread, the session is still closed and opened again.
            Steady.NeedRoom();
            new Thread(() => Steady.Try("read-check", () => CheckReading(), bus.Info)) { IsBackground = true, Name = "read-check" }.Start();
            session.Source.Process();
        }
        finally { session.Dispose(); }
    }

    /// <summary>After a gap in the event stream: processes whose end was missed.</summary>
    internal void Gone(Func<int, bool> running)
    {
        lock (gate)
            foreach (var p in live.Values.Where(p => p.Pid > 4 && !running(p.Pid)).ToList())
                Ended(p, DateTime.Now);
    }

    public void Stop()
    {
        try { session?.Stop(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        session?.Dispose();
        inspector.Dispose();
        agentFiles.Dispose();
    }

    // --- Processes ---------------------------------------------------------------------------------

    // Windows may tell of a program's last packets after it told that the program ended.
    private readonly Dictionary<int, (Proc P, long At)> justEnded = new();
    private const int LateMs = 10_000;

    private Proc Get(int pid)
    {
        if (live.TryGetValue(pid, out var p))
            return p;
        if (justEnded.TryGetValue(pid, out var late) && Environment.TickCount64 - late.At < LateMs)
            return late.P;
        p = new Proc { Pid = pid, Start = Native.StartedAt(pid) ?? DateTime.Now, Image = pid == 4 ? "System" : Native.ImagePath(pid) };
        live[pid] = p;
        return p;
    }

    private void OnProcessStart(ProcessTraceData d)
    {
        Interlocked.Increment(ref ProcEvents);
        Started(d.ProcessID, d.ParentID, d.ImageFileName, d.CommandLine ?? "", d.TimeStamp, isNew: d.Opcode == TraceEventOpcode.Start);
    }

    private const int LongCommand = 200;
    /// <summary>Asks the process for its whole command line (the tests put their own here).</summary>
    internal Func<int, string> FullCommand = Native.CommandLine;

    internal void Started(int pid, int parentPid, string image, string commandLine, DateTime at, bool isNew)
    {
        lock (gate)
        {
            var guessed = false;
            // The kernel event has only the file name; the full path comes from the process itself.
            if (!image.Contains('\\'))
            {
                var full = Native.ImagePath(pid);
                // A process that is gone already (or protected) still names its file in the command line.
                if (full.Length == 0)
                {
                    full = Rules.ImageFromCommandLine(commandLine, image);
                    guessed = full.Length > 0;
                }
                if (full.Length > 0) image = full;
            }
            // Windows cuts long command lines in the event; the process itself still has the whole one.
            if (isNew && commandLine.Length >= LongCommand && FullCommand(pid) is { } line && line.Length > commandLine.Length &&
                line.StartsWith(commandLine.TrimEnd(), StringComparison.Ordinal))
                commandLine = line;
            if (live.TryGetValue(pid, out var old))
            {
                // The list of running processes Windows sends when the event stream is started again: what is
                // already known about them stays.
                if (!isNew && commandLine.Length > 0 && old.CommandLine.StartsWith(commandLine.TrimEnd(), StringComparison.Ordinal))
                    return;
                Ended(old, at); // its end was missed
            }
            var p = new Proc
            {
                Pid = pid,
                ParentPid = parentPid,
                Image = image,
                ImageGuessed = guessed,
                CommandLine = commandLine,
                // One that was running before Messiah: the event says when the list was made, not when it started.
                Start = isNew ? at : Native.StartedAt(pid) ?? at,
            };
            if (live.TryGetValue(parentPid, out var parent))
            {
                p.Parent = parent;
                parent.Children.Add(p);
            }
            // A script host counts as the AI tool only when nothing above it is one: powershell started by Claude with
            // "claude" somewhere in its command is Claude's shell, and the signal should name Claude.
            SetAi(p);
            live[pid] = p;

            // Already running when Messiah started: remember only.
            inspector.Started(p, baseline: !isNew);
            if (!isNew)
                return;
            Activity.Started(p);
            if (p.AiTool != null && p.Ai != p)
                Work.Ran(p.AiTool, p.Name);
            OnNewProcess(p);
            Prune();
        }
    }

    private void SetAi(Proc p)
    {
        var inherited = p.Parent?.Ai;
        var tool = AiTools.Of(p.Image, p.CommandLine, () => p.Folder);
        p.Ai = tool != null && (inherited == null || !Rules.Interpreters.Contains(p.Name)) ? p : inherited;
        // A link pressed in an AI tool may be what starts your browser: all you do in it is not the tool's work.
        var yours = Rules.Browsers.Contains(p.Name) && !p.CommandLine.Contains("--headless", StringComparison.OrdinalIgnoreCase) &&
                    !p.CommandLine.Contains("--remote-debugging", StringComparison.OrdinalIgnoreCase);
        p.AiTool = p.Ai == p ? tool!.Id : yours && !Rules.Browsers.Contains(p.Parent?.Name ?? "") ? null : p.Parent?.AiTool;
        Work.Works(p.Pid, p.AiTool);
    }

    /// <summary>You marked a program as an AI tool, or took that back: what runs now is told apart again.</summary>
    internal void TellAiAgain()
    {
        lock (gate)
            foreach (var p in live.Values.OrderBy(p => p.Start).ToList())
                SetAi(p);
    }

    private void OnNewProcess(Proc p)
    {
        var parent = p.Parent;
        var interp = Rules.Interpreters.Contains(p.Name);

        var hidden = Rules.HiddenCommand(p.CommandLine);
        if (hidden != null)
        {
            // Many programs (installers, editors, AI tools) hide ordinary commands this way, so show the text
            // and go red only when the hidden text itself is dangerous.
            var inner = Rules.DangerousCommand(hidden);
            if (inner == null && KnownCommands.Of(p.Image, p.CommandLine, hidden) == KnownCommands.ReadsSignature)
                bus.Raise(new Signal
                {
                    Kind = "hidden", Severity = Severity.Gray,
                    Title = T($"{p.Ai?.Name ?? parent?.Name ?? p.Name} провери подписа на файл"),
                    What = T($"{p.Chain()} пусна скрита команда. Messiah я познава: тя само чете кой е подписал един файл. Не променя и не изпраща нищо.") + "\n\n" +
                           T("Цялата команда:") + "\n" + Rules.Cut(hidden.Trim(), 2500),
                    Why = T("Така програмите проверяват дали новата им версия е истинска, преди да я инсталират."),
                    Todo = T("Нищо."),
                    Key = $"hidden|{parent?.KeyImage}|{KnownCommands.ReadsSignature}",
                    Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
                });
            else bus.Raise(new Signal
            {
                Kind = inner != null ? "command" : "hidden", Severity = inner != null ? Severity.Red : Severity.Yellow, Learnable = inner == null,
                Title = inner != null ? T($"{p.Name} изпълни скрита опасна команда") : T($"{(p.Ai != null && p.Ai != p ? p.Ai.Name : p.Name)} изпълни скрита команда"),
                What = T($"{p.Chain()} пусна PowerShell с кодиран текст.") + (inner != null ? $" ({inner.Value.Text})" : "") + "\n\n" +
                       T("Цялата команда:") + "\n" + Rules.Cut(hidden.Trim(), 2500),
                Why = T("Кодираният текст не се вижда в списъка с процеси. Така зловредните програми крият какво правят."),
                Todo = inner != null
                    ? Rules.Advice(inner.Value.Text).Todo
                    : T("Прочети разчетения текст. Ако програмата, която го пусна, е позната, натисни „Това е нормално“."),
                Key = $"hidden|{parent?.KeyImage}|{inner?.Text}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            });
        }
        else if (Rules.DangerousCommand(p.CommandLine) is { } danger)
        {
            p.Danger = danger.Text;
            // bash starts itself twice more with the same command: one signal, not three.
            var told = parent != null && parent.Danger == p.Danger && parent.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase) &&
                       Rules.SameCommand(parent.CommandLine, p.CommandLine);
            if (!told) bus.Raise(new Signal
            {
                Kind = "command", Severity = danger.Sev,
                Title = T($"{p.Name} изпълни опасна команда"),
                What = $"{p.Chain()}: {danger.Text}.",
                Why = Rules.Advice(danger.Text).Why,
                Todo = Rules.Advice(danger.Text).Todo,
                Key = $"command|{parent?.KeyImage}|{danger.Text}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            });
        }

        if (Rules.IsRemoteTool(p.Name))
        {
            bus.Raise(new Signal
            {
                Kind = "remote-tool", Severity = Severity.Yellow, Learnable = true,
                Title = T($"Пусната е програма за отдалечен достъп: {p.Name}"),
                What = T($"{parent?.Chain() ?? T("Непознат процес")} пусна {People.Short(p.Image)}."),
                Why = T("С такава програма някой друг може да вижда екрана ти и да управлява компютъра. Измамници по телефона искат точно това."),
                Todo = T("Ако някой те е помолил по телефона да я пуснеш, затвори я веднага. Ако я ползваш ти, натисни „Това е нормално“."),
                Key = $"remote-tool|{Rules.Stable(p.Image)}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            });
        }

        if (parent != null && interp && Rules.DocumentOpeners.Contains(parent.Name))
        {
            var browser = Rules.Browsers.Contains(parent.Name);
            bus.Raise(new Signal
            {
                Kind = "from-document", Severity = Severity.Red,
                Title = T($"{parent.Name} пусна {p.Name}"),
                What = T($"{(browser ? T("Браузърът") : T("Програмата за поща/документи"))} {parent.Name} стартира {p.Name}: {Rules.Cut(p.CommandLine, 200)}"),
                Why = T("Така работят заразените прикачени файлове и страници: документът пуска команда."),
                Todo = T("Спри процеса. Затвори документа или страницата и не разрешавай макроси."),
                Key = $"from-document|{parent.KeyImage}|{p.Name}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            });
        }

        if (interp && p.Ai != null && p.Ai != p)
        {
            // A hidden command was already told, decoded: not a second time in letters nobody can read.
            if (hidden == null || bus.CurrentConfig.IsOff("hidden"))
            bus.Raise(new Signal
            {
                Kind = "ai-script", Severity = Severity.Gray,
                Title = T($"{p.Ai.Name} пусна {p.Name}"),
                What = $"{p.Chain()}: {Rules.Cut(p.CommandLine, 200)}",
                Why = T("ИИ инструмент изпълнява команди на компютъра. Messiah следи какво пипат."),
                Todo = T("Нищо, ако работиш с този инструмент. Messiah ще вдигне сигнал, ако скриптът стигне до лични файлове или тайни."),
                Key = $"ai-script|{p.Ai.KeyImage}|{p.Name}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            });
        }
        else if (interp && parent != null && parent.Ai == null && !Rules.Interpreters.Contains(parent.Name) &&
                 Rules.IsUserWritable(parent.Image))
        {
            bus.Raise(new Signal
            {
                Kind = "script", Severity = Severity.Yellow, Learnable = true,
                Title = T($"{parent.Name} пусна {p.Name}"),
                What = T($"Програма извън Program Files ({People.Short(parent.Image)}) стартира {p.Name}: {Rules.Cut(p.CommandLine, 200)}"),
                Why = T("Инсталирани от теб програми и скриптове могат да пускат команди, които не виждаш."),
                Todo = T("Ако познаваш програмата, натисни „Това е нормално“. Ако не, виж какво е пипнал скриптът."),
                Key = $"script|{parent.KeyImage}|{p.Name}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            });
        }

        if (Rules.IsTempOrDownloads(p.Image))
        {
            bus.Raise(new Signal
            {
                Kind = "new-program", Severity = Severity.Yellow, Learnable = true,
                Title = T($"Пусната програма от {(p.Image.Contains(@"\Downloads\", StringComparison.OrdinalIgnoreCase) ? T("Изтеглени") : T("временна папка"))}"),
                What = T($"{People.Short(p.Image)} е стартирана от {parent?.Chain() ?? T("непознат")}."),
                Why = T("Изтеглени файлове и програми от временни папки са най-честият начин да се зарази компютър."),
                Todo = T("Ако не знаеш какво е, спри я и не я пускай отново."),
                Key = $"new-program|{p.KeyImage}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            });
        }
    }

    private void OnProcessStop(ProcessTraceData d)
    {
        Interlocked.Increment(ref ProcEvents);
        Stopped(d.ProcessID, d.TimeStamp);
    }

    internal void Stopped(int pid, DateTime at)
    {
        lock (gate)
            if (live.TryGetValue(pid, out var p))
                Ended(p, at);
    }

    private void Ended(Proc p, DateTime at)
    {
        FlushUdp();
        live.Remove(p.Pid);
        p.End = at;
        if (justEnded.Count >= 1000)
            ForgetLate();
        if (justEnded.Count < 1000)
            justEnded[p.Pid] = (p, Environment.TickCount64);
        if (p.Acted || p.Children.Any(c => c.Acted) || (p.Ai != null && Rules.Interpreters.Contains(p.Name)))
        {
            p.Kept = true;
            dead.Add(p);
            if (p.Acted)
                store.AddStory(p.Pid, p.Image, p.Story(T("приключи")));
        }
        else
            p.Detach();
    }

    /// <summary>Forget finished processes after 30 minutes.</summary>
    private void Prune()
    {
        if (DateTime.UtcNow - lastPrune < TimeSpan.FromMinutes(1))
            return;
        lastPrune = DateTime.UtcNow;
        ForgetLate();
        EndNameless();
        Forget(DateTime.Now - TimeSpan.FromMinutes(30));
        foreach (var p in live.Values)
            p.Trim();
        if (pendingCreates.Count > 20000)
            pendingCreates.Clear();
        if (pendingOpenIf.Count > 20000)
            pendingOpenIf.Clear();
        if (pendingDeletes.Count > 20000)
            pendingDeletes.Clear();
        if (pendingWork.Count > 20000)
            pendingWork.Clear();
        if (pendingVisits.Count > 20000)
            pendingVisits.Clear();
        if (pendingLocked.Count > 20000)
            pendingLocked.Clear();
        Work.Prune(pid => live.ContainsKey(pid) || justEnded.ContainsKey(pid));
        foreach (var p in live.Values.Where(p => p.Probes.Count > 0 && p.ProbeRaised == null && DateTime.Now - p.ProbeAt > TimeSpan.FromSeconds(30)).ToList())
            RaiseScan(p);
    }

    private void ForgetLate()
    {
        lock (gate)
            foreach (var pid in justEnded.Where(kv => Environment.TickCount64 - kv.Value.At >= LateMs).Select(kv => kv.Key).ToList())
                justEnded.Remove(pid);
    }

    /// <summary>One seen without its start (its events came before or long after its life) is looked up again, and let go if it is gone.</summary>
    internal void EndNameless()
    {
        lock (gate)
            foreach (var p in live.Values.Where(p => p.Image.Length == 0).ToList())
                if (Native.ImagePath(p.Pid) is { Length: > 0 } image)
                    p.Image = image;
                else if (!Native.Running(p.Pid))
                    Ended(p, DateTime.Now);
    }

    internal void Forget(DateTime endedBefore)
    {
        lock (gate)
        {
            var old = dead.Where(p => p.End < endedBefore).ToList();
            foreach (var p in old)
                p.Kept = false;
            dead.RemoveAll(p => !p.Kept);
            foreach (var p in old)
                p.Detach();
        }
    }

    // --- Files -------------------------------------------------------------------------------------

    private void OnCreate(FileIOCreateTraceData d)
    {
        Interlocked.Increment(ref FileEvents);
        var path = d.FileName;
        var pid = d.ProcessID;
        if (contents.Follows(d.FileObject))
            contents.Reused(d.FileObject);
        if (pid == ownPid && probe is { } me && path.Contains(ProbeName) && (int)d.CreateDisposition is 1 or 3)
            pendingOpenIf[d.IrpPtr] = (me, Path.Combine(Paths.DataDir, Path.GetFileName(path)), d.FileObject);
        if (pid <= 0 || pid == ownPid || string.IsNullOrEmpty(path))
            return;
        if (((int)d.CreateOptions & FileDirectoryFile) != 0 && (int)d.CreateDisposition == 2)
            Work.MadeFolder(pid, path);
        if (guard.Locked(path.TrimEnd('\\')) is { } locked)
            lock (gate)
                pendingLocked[d.IrpPtr] = (Get(pid), path, locked, ((int)d.CreateOptions & FileDirectoryFile) == 0 && !path.EndsWith('\\'));
        // A folder named with a trailing "\" is a folder, not a file. Listing a folder shows names, not contents:
        // not even a guarded one counts (the bait file catches programs that sweep everything).
        if (path.EndsWith('\\'))
            return;
        if (AgentFiles.IsAgentFile(path))
        {
            var how = (int)d.CreateDisposition;
            lock (gate)
                agentFiles.Touched(path, wrote: how is 0 or 2 or 4 or 5, Get(pid));
        }
        // file.txt:Zone.Identifier is the "downloaded from the internet" note Windows keeps next to a file, not its contents.
        var stream = path.IndexOf(':', 2);
        if (stream > 0)
        {
            if (path.EndsWith(":Zone.Identifier", StringComparison.OrdinalIgnoreCase))
                return;
            path = path[..stream];
        }
        path = UsbDrives.Letters(path);
        if (((int)d.CreateOptions & FileDirectoryFile) == 0)
            Follow(pid, path, (int)d.CreateDisposition);
        var personal = Rules.IsPersonalData(path);
        var asFile = ((int)d.CreateOptions & FileDirectoryFile) == 0;
        var deletes = asFile && ((int)d.CreateOptions & FileDeleteOnClose) != 0 && (int)d.CreateDisposition is 1 or 3;
        if (asFile && !deletes && (int)d.CreateDisposition is 1 or 3 && Work.Tool(pid) != null)
            lock (gate)
                pendingWork[d.IrpPtr] = (pid, path, d.FileObject);
        if (deletes && (personal || Projects.Counts(path) || Projects.RootFromMark(path) != null))
            lock (gate)
                pendingDeletes[d.IrpPtr] = (pid, path);
        else if (asFile && !personal && (int)d.CreateDisposition is 0 or 2 or 3 or 5 && Projects.Counts(path))
            lock (gate)
                pendingCreates[d.IrpPtr] = (Get(pid), path);
        var guarded = guard.Match(path, d.TimeStamp);
        if (!personal && guarded == null && !Rules.MaybeSecret(path))
            return;
        // Opening a folder (to list it or watch it) is not reading a file.
        if (((int)d.CreateOptions & FileDirectoryFile) != 0)
            return;

        lock (gate)
        {
            var p = Get(pid);
            if (guarded is { } g && !(g.Folder.Locked && !g.Folder.Paused)) // a locked one: when it is known whether Windows let it in
            {
                OnGuard(p, path, g.Folder, g.Bait);
                if (g.Bait)
                    guard.Baits.Decided(path);
            }
            // Only a create that may replace the file can be a change (supersede, overwrite, overwrite-if, open-if);
            // a plain open for reading is not.
            var disposition = (int)d.CreateDisposition;
            if (guarded is { Bait: false } v && !deletes && disposition is 1 or 3 && p.Pid != 4 && p.Image.Length > 0 &&
                (guard.Allowed(p) || v.Folder.Allows(p.Image)) && !OfTheFolder(path))
                pendingVisits[d.IrpPtr] = (p, path, v.Folder.Path, d.FileObject);
            if (personal && disposition is 0 or 2 or 3 or 4 or 5)
                pendingCreates[d.IrpPtr] = (p, path);
            if (disposition is 1 or 3)
                p.Noticed(path);
            if (p.IsReader || deletes)
                return;
            // Creating or overwriting a file is writing, not reading (a download, a save).
            if (disposition is 0 or 2 or 4 or 5)
                return;
            // Open, or open-if: it is a read only if the file was there. Wait for the end of the create to know:
            // a file that does not exist was asked for, not read (a scan asking a web server for .env).
            if (disposition is 1 or 3)
                pendingOpenIf[d.IrpPtr] = (p, path, d.FileObject);
        }
    }

    /// <summary>A program opened an existing file to read it.</summary>
    internal void Read(int pid, string path)
    {
        lock (gate)
        {
            Get(pid).Noticed(path);
            if (!Get(pid).IsReader)
                Read(Get(pid), path, Rules.IsPersonalData(path));
        }
    }

    private void Read(Proc p, string path, bool personal)
    {
        // Its own work is not your data: a file it made, or made and renamed (a browser's download.tmp → name.txt).
        if (OwnWork(p, path))
            return;
        // A folder opened by its name alone (no trailing "\", no folder flag) is still a folder.
        if (Path.GetExtension(path).Length == 0 && Directory.Exists(path))
            return;
        // Its own data is no secret to a program, but only if it is that program and not just named like it.
        var secret = Rules.Secret(path, p.Name);
        if (secret == null && Rules.MaybeSecret(path) && !p.Genuine)
            secret = Rules.Secret(path, "");
        if (secret != null)
        {
            if (p.Serving)
            {
                Probe(p, path, found: true);
                if (p.Fresh.ContainsKey(path))
                    return;
                FlushUdp(); // sent before this read
                p.Remember(path, secret);
                foreach (var a in p.SelfAndAncestors())
                    a.TreeRead++;
            }
            else
                OnSecret(p, path, secret);
        }
        else if (personal && p.Personal.Add(path))
            OnPersonalRead(p, path);
    }

    // What a browser calls a file while it is still downloading it.
    private static readonly System.Text.RegularExpressions.Regex Unfinished =
        new(@"(\.(crdownload|opdownload|part)|\\[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\.tmp)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static bool OwnWork(Proc p, string path)
    {
        if (p.Created.Contains(path) || OwnRenamedHere(p, path))
            return true;
        // A browser is many processes: one of them makes the file and another opens it.
        for (var a = p.Parent; a != null && Same(a); a = a.Parent)
            if (a.Created.Contains(path) || OwnRenamedHere(a, path))
                return true;
        foreach (var c in p.Children)
            if (Same(c) && (c.Created.Contains(path) || OwnRenamedHere(c, path)))
                return true;
        // It came from the internet a moment ago; only for the real browser, not for a program named like one.
        return Rules.Browsers.Contains(p.Name) && Unfinished.IsMatch(path) && p.Genuine;

        bool Same(Proc other) => p.Image.Contains('\\') && other.Image.Equals(p.Image, StringComparison.OrdinalIgnoreCase);
    }

    private static bool OwnRenamedHere(Proc p, string path)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        if (!p.OwnRenamed.TryGetValue(dir, out var at) || DateTime.Now - at > TimeSpan.FromSeconds(30))
            return false;
        // Only a file that came into being while this program was running can be the renamed one.
        try
        {
            if (File.GetCreationTime(path) < p.Start)
                return false;
        }
        catch { return false; }
        p.Created.Add(path);
        return true;
    }

    /// <summary>The create finished: was the file new, or an existing one that got overwritten?</summary>
    private void OnOpEnd(FileIOOpEndTraceData d)
    {
        if (pendingCreates.Count == 0 && pendingOpenIf.Count == 0 && pendingDeletes.Count == 0 && pendingWork.Count == 0 && pendingVisits.Count == 0 && pendingLocked.Count == 0)
            return;
        lock (gate)
        {
            if (pendingLocked.Remove(d.IrpPtr, out var shut))
            {
                if (d.NtStatus == unchecked((int)0xC0000022)) // access denied
                    OnRefused(shut.P, shut.Folder);
                else if (d.NtStatus == 0 && shut.AsFile && !shut.Path.Equals(shut.Folder.Path, StringComparison.OrdinalIgnoreCase))
                    OnGuard(shut.P, shut.Path, shut.Folder, bait: false);
            }
            if (pendingWork.Remove(d.IrpPtr, out var work) && d.NtStatus == 0 && (ulong)d.ExtraInfo == FileOpened)
                Work.Opened(work.Handle, work.Pid, work.Path, Tells);
            if (pendingVisits.Remove(d.IrpPtr, out var visit) && d.NtStatus == 0 && (ulong)d.ExtraInfo == FileOpened)
            {
                if (Tells)
                    Visits.Opened(visit.Handle, visit.P, visit.Path, visit.Folder);
                else if (Path.GetExtension(visit.Path).Length > 0) // folders are opened too
                    Visited(visit.P, visit.Path, visit.Folder);
            }
            if (pendingDeletes.Remove(d.IrpPtr, out var gone) && d.NtStatus == 0 && (ulong)d.ExtraInfo == FileOpened)
                OnChange(gone.Pid, gone.Path, "delete");
            if (pendingOpenIf.Remove(d.IrpPtr, out var open))
            {
                if (d.NtStatus == 0 && (ulong)d.ExtraInfo == FileOpened)
                {
                    if (open.P != probe)
                        Read(open.P, open.Path, Rules.IsPersonalData(open.Path));
                    OpenedAs(open.Handle, open.P, open.Path);
                }
                else if (d.NtStatus == 0 && (ulong)d.ExtraInfo == FileCreated)
                    open.P.Created.Add(open.Path);
                else if (d.NtStatus != 0 && Rules.MaybeSecret(open.Path))
                    Probe(open.P, open.Path, found: false);
            }
            if (!pendingCreates.Remove(d.IrpPtr, out var hit) || d.NtStatus != 0)
                return;
            var info = (ulong)d.ExtraInfo;
            if (!Rules.IsPersonalData(hit.Path))
            {
                if (info == FileCreated)
                    justMade.Add(hit.Path);
                return;
            }
            if (info == FileCreated)
                hit.P.Created.Add(hit.Path);
            else if ((info == FileOverwritten || info == FileSuperseded) && !hit.P.Created.Contains(hit.Path))
                Change(hit.P, hit.Path, "overwrite");
        }
    }

    internal void OnChange(int pid, string? path, string how)
    {
        Interlocked.Increment(ref FileEvents);
        if (pid <= 0 || pid == ownPid || string.IsNullOrEmpty(path))
            return;
        if (how != "delete")
            Work.Changed(pid, path);
        else if (!justMade.Has(path))
            Work.Deleted(pid, path);
        if (how != "delete" && AgentFiles.IsAgentFile(path))
            lock (gate)
                agentFiles.Touched(path, wrote: true, Get(pid));
        if (!Rules.IsPersonalData(path))
        {
            if (how == "delete")
                OnProjectDelete(pid, path);
            return;
        }
        lock (gate)
        {
            var p = Get(pid);
            if (p.Created.Contains(path))
            {
                if (how == "rename")
                    p.OwnRenamed[Path.GetDirectoryName(path) ?? ""] = DateTime.Now;
            }
            else
                Change(p, path, how);
        }
    }

    private void OnPersonalRead(Proc p, string path)
    {
        FlushUdp(); // sent before this read
        Activity.Read(p);
        Traffic.Touched(p, Touch.Personal);
        p.Remember(path, null);
        foreach (var a in p.SelfAndAncestors())
            a.TreeRead++;
        var cfg = config();
        var now = DateTime.Now;
        p.RecentPersonal.Enqueue(now);
        p.LastPersonal.Enqueue((now, path));
        if (p.LastPersonal.Count > Picture.LastFiles)
            p.LastPersonal.Dequeue();
        while (p.RecentPersonal.Count > 0 && now - p.RecentPersonal.Peek() > TimeSpan.FromSeconds(cfg.SweepSeconds))
            p.RecentPersonal.Dequeue();

        if (now - p.SweepAt > Again && p.RecentPersonal.Count >= cfg.SweepFiles)
        {
            p.SweepAt = now;
            var risky = (Rules.Interpreters.Contains(p.Name) && p.Ai != null) || Rules.IsTempOrDownloads(p.Image);
            var label = People.Label(path) ?? "лични";
            bus.Raise(new Signal
            {
                Kind = "sweep", Severity = risky ? Severity.Red : Severity.Yellow, Learnable = !risky,
                Title = T($"{p.Name} претърсва лични файлове"),
                What = T($"{p.Chain()} отвори {p.RecentPersonal.Count} лични файла за под {cfg.SweepSeconds} s: {Proc.Folders(p.Personal)}.") +
                       (p.Ai != null ? T($" Пуснат е от ИИ инструмента {p.Ai.Name}.") : ""),
                Why = T("Програми, които крадат данни, първо обхождат документите и снимките."),
                Todo = T("Ако програмата трябва да чете тези файлове (архив, редактор, ИИ, на който си дал задача), натисни „Това е нормално“. Ако не — спри я."),
                Key = $"sweep|{p.KeyProgram}|{label}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
                Replay = Replay.Of(p, p.Fresh.Select(f => Replay.Open(f.Key, f.Value))),
            });
        }
        CheckLeak(p);
    }

    private void OnSecret(Proc p, string path, string what)
    {
        var fresh = p.Secrets.TryAdd(path, what);
        if (fresh)
        {
            FlushUdp(); // sent before this read
            p.Remember(path, what);
            Traffic.Touched(p, Touch.Secret);
            foreach (var a in p.SelfAndAncestors())
                a.TreeRead++;
        }
        var data = BrowserData.Of(path);
        var kind = data?.Kind;
        // One browser has several such files. After its passwords, its cookies or key are no news; the other way round they are.
        string Told(BrowserData.Kind k) => $"{data?.Browser}|{k}";
        var due = kind is { } mine
            ? Enum.GetValues<BrowserData.Kind>().Where(k => k >= mine).All(k => DateTime.Now - p.SecretAt.GetValueOrDefault(Told(k)) > Again)
            : DateTime.Now - p.SecretAt.GetValueOrDefault(what) > Again;
        if (fresh && due)
        {
            p.SecretAt[kind is { } now ? Told(now) : what] = DateTime.Now;
            var browsers = p.Secrets.Keys.Select(BrowserData.Of).Where(b => b?.Kind != null).Select(b => b!.Value.Browser).Distinct().Order().ToList();
            var installed = !Rules.Interpreters.Contains(p.Name) && !Rules.IsTempOrDownloads(p.Image);
            bus.Raise(new Signal
            {
                Kind = "secret", Severity = Severity.Red,
                Title = T($"{p.Name} отвори {what}"),
                What = T($"{p.Chain()} отвори {People.Short(path)}.") + (p.Ai != null ? T($" Пуснат е от ИИ инструмента {p.Ai.Name}.") : ""),
                Why = kind is { } k ? BrowserData.Why(k, browsers) : T("С тези файлове някой може да влезе в профилите ти, без да знае паролата."),
                Todo = kind is { } t ? BrowserData.Todo(t, installed) : T("Ако не е програма, на която вярваш, спри я, блокирай ѝ интернета и смени паролите си."),
                Key = $"secret|{p.KeyProgram}|{what}",
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
                Replay = Replay.Of(p, new[] { Replay.Open(path, new Proc.Opened(what, p.Name, DateTime.Now)) }),
            });
        }
        CheckLeak(p);
    }

    private void Change(Proc p, string path, string how)
    {
        if (p.IsReader)
            return;
        var added = how == "delete" ? p.Deleted.Add(path) : p.Changed.Add(path);
        if (!added)
            return;
        Traffic.Touched(p, how == "delete" ? Touch.Deleted : Touch.Changed);
        var cfg = config();
        var now = DateTime.Now;
        p.RecentChanges.Enqueue(now);
        while (p.RecentChanges.Count > 0 && now - p.RecentChanges.Peek() > TimeSpan.FromSeconds(cfg.SweepSeconds))
            p.RecentChanges.Dequeue();
        if (now - p.ChangeAt <= Again || p.RecentChanges.Count < cfg.ChangeFiles)
            return;
        p.ChangeAt = now;
        var all = p.Changed.Concat(p.Deleted).ToList();
        bus.Raise(new Signal
        {
            Kind = "mass-change", Severity = Severity.Red,
            Title = T($"{p.Name} променя или трие много твои файлове"),
            What = T($"{p.Chain()} промени {p.Changed.Count} и изтри {p.Deleted.Count} съществуващи лични файла за под {cfg.SweepSeconds} s: {Proc.Folders(all)}."),
            Why = T("Така изглежда криптиращ вирус или скрипт, който чисти след себе си."),
            Todo = T("Ако не го правиш ти, спри процеса веднага и не рестартирай компютъра, преди да провериш."),
            Key = $"mass-change|{p.KeyProgram}",
            Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            // Which file went when is not kept, only when and where most of them are.
            Replay = Replay.Of(p, p.RecentChanges.Select(at => new Replay.Step(at, p.Deleted.Count > p.Changed.Count ? "delete" : "change", p.Name,
                People.Short(all.GroupBy(x => Path.GetDirectoryName(x) ?? x, StringComparer.OrdinalIgnoreCase).MaxBy(g => g.Count())!.Key), 1)).ToList()),
        });
    }

    /// <summary>How long to wait for the rest of the files before telling how many are gone. Tests do not wait.</summary>
    internal TimeSpan GoneSettle = TimeSpan.FromSeconds(3);
    internal Task GoneLook = Task.CompletedTask;
    internal void NewFile(string path) => justMade.Add(path);

    private void OnProjectDelete(int pid, string path)
    {
        var root = Projects.RootFromMark(path);
        var counts = Projects.Counts(path);
        if (root == null && !counts)
            return;
        lock (gate)
        {
            var p = Get(pid);
            if (p.IsReader)
                return;
            if (root != null && p.GoneRoots.Count < 100)
                p.GoneRoots.Add(root);
            if (!counts || justMade.Has(path))
                return;
            var cfg = config();
            var now = DateTime.Now;
            p.RecentGone.Enqueue((now, path));
            while (p.RecentGone.Count > 2000 || now - p.RecentGone.Peek().At > TimeSpan.FromSeconds(cfg.SweepSeconds))
                p.RecentGone.Dequeue();
            // Finding the project asks the disk, so not for every file and not on this thread.
            if (p.RecentGone.Count < cfg.ChangeFiles || now < p.GoneLookAt)
                return;
            p.GoneLookAt = now + GoneSettle + TimeSpan.FromSeconds(10);
            GoneLook = Task.Run(async () =>
            {
                try
                {
                    var links = Projects.Links(); // now: the link itself is usually deleted last
                    var made = links.ToDictionary(l => l.Link, l => MadeAt(l.Link), StringComparer.OrdinalIgnoreCase);
                    await Task.Delay(GoneSettle);
                    LookAtGone(p, links, made);
                }
                catch (Exception e) { bus.Info(T("Изтритото от проект не беше проверено: ") + e.Message); }
            });
        }
    }

    private static DateTime? MadeAt(string link)
    {
        try { return new DirectoryInfo(link) is { Exists: true } d ? d.CreationTime : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void LookAtGone(Proc p, List<(string Link, string Target)> links, Dictionary<string, DateTime?> made)
    {
        List<string> paths, marks;
        Dictionary<string, DateTime> when;
        lock (gate)
        {
            when = p.RecentGone.GroupBy(g => g.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().At, StringComparer.OrdinalIgnoreCase);
            paths = p.RecentGone.Select(g => g.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            marks = p.GoneRoots.ToList();
        }
        // A file that is there again was replaced, not lost.
        var asked = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var gone = paths.Where(x => !File.Exists(x)).Select(x => (Path: x, Root: Projects.RootOf(x, marks, asked))).Where(x => x.Root != null)
            .GroupBy(x => x.Root!, x => x.Path, StringComparer.OrdinalIgnoreCase).MaxBy(g => g.Count());
        var cfg = config();
        if (gone == null || gone.Count() < cfg.ChangeFiles)
            return;
        var root = gone.Key;
        var through = links.Where(l => gone.Any(f => Projects.Inside(f, l.Target))).Take(3).ToList();
        var git = p.Name.Equals("git.exe", StringComparison.OrdinalIgnoreCase);
        var makers = through.Select(l => Work.MakerOf(store, l.Link)).ToList();
        lock (gate)
        {
            var now = DateTime.Now;
            if (p.GoneToldAt.TryGetValue(root, out var told) && now - told <= Again)
                return;
            p.GoneToldAt[root] = now;
            var name = Path.GetFileName(root);
            bus.Raise(new Signal
            {
                Kind = "mass-change", Severity = git ? Severity.Yellow : Severity.Red,
                Title = T($"{p.Name} изтри много файлове от проекта „{name}“"),
                What = T($"{p.Chain()} изтри поне {gone.Count()} файла от {root} за под {cfg.SweepSeconds} s: {Proc.Folders(gone)}.") +
                    (through.Count == 0 ? "" : "\n\n" + T("Триенето вероятно минава през връзка. Програмата може да чисти временна папка, но файловете изчезват от истинския проект:") +
                        string.Concat(through.Select((l, i) => $"\n• {l.Link} → {l.Target}" + (makers[i] is { } m ? T($" (направена от {AiTools.ById(m).Name})") : "")))),
                Why = git ? T("Git трие файлове и при обичайна работа, например при смяна на клон. Но така може да изчезне и работа, която не е записана.")
                    : T("Изтритото от програма обикновено не минава през Кошчето. Това може да е чистене, което е стигнало твърде далеч."),
                Todo = T($"Ако не си го искал, спри програмата веднага и не записвай нищо на диск {root[..2]}, докато не провериш какво липсва и имаш ли копие."),
                Key = $"mass-change|{p.KeyProgram}|{root.ToLowerInvariant()}", AiTool = makers.OfType<string>().FirstOrDefault(),
                Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
                Replay = Replay.Of(p, gone.Select(f => Replay.Gone(when[f], p.Name, f)).Concat(through
                    .Select((l, i) => made.GetValueOrDefault(l.Link) is { } at ? new Replay.Step(at, "link", makers[i] is { } m ? AiTools.ById(m).Name : "", l.Target, File: l.Link) : null).OfType<Replay.Step>())),
            });
        }
    }

    // --- Network -----------------------------------------------------------------------------------

    // UDP (QUIC, HTTP/3, calls, games) comes as many small packets, each its own event. The first packet to an address
    // counts at once, the rest in portions: every 64 KB, every second, and before anything that depends on the order.
    private readonly Dictionary<(int Pid, System.Net.IPAddress Addr, int Port), int> udp = new();
    private long udpFlushed;

    internal void OnUdp(int pid, System.Net.IPAddress addr, int port, int size)
    {
        if (pid <= 0 || pid == ownPid || size <= 0)
            return;
        lock (gate)
        {
            var key = (pid, addr, port);
            if (!udp.TryGetValue(key, out var waiting))
            {
                udp[key] = 0;
                OnSend(pid, addr.ToString(), port, size);
            }
            else if (waiting + size < 64 * 1024)
                udp[key] = waiting + size;
            else
            {
                udp[key] = 0;
                OnSend(pid, addr.ToString(), port, waiting + size);
            }
            if (Environment.TickCount64 - udpFlushed > 1000)
                FlushUdp();
        }
    }

    /// <summary>Counts what is still waiting. Also called from the guard's loop, for the last packets.</summary>
    internal void FlushUdp()
    {
        lock (gate)
        {
            udpFlushed = Environment.TickCount64;
            if (udp.Count == 0)
                return;
            var waiting = udp.Where(kv => kv.Value > 0).ToList();
            udp.Clear();
            foreach (var ((pid, addr, port), bytes) in waiting)
                OnSend(pid, addr.ToString(), port, bytes);
        }
    }

    /// <summary>Received data is only counted (see Traffic). For UDP Windows may give either end first, so both are looked at.</summary>
    internal void OnReceive(int pid, System.Net.IPAddress addr, System.Net.IPAddress? other, int size, int ownPort = 0, int port = 0)
    {
        Interlocked.Increment(ref NetEvents);
        if (pid <= 0 || size <= 0)
            return;
        if (Traffic.IsThisComputer(addr))
        {
            HandedTo(pid, addr, ownPort, port);
            return;
        }
        var home = Traffic.IsHome(addr) && (other == null || Traffic.IsHome(other));
        lock (gate)
            Traffic.Add(Named(pid), size, sent: false, home, addr, other);
        if (!home)
            Work.Talked(pid, other != null && Traffic.IsHome(addr) ? other : addr, size, sent: false);
    }

    /// <summary>The process, with its full path if Windows still gives one.</summary>
    /// <summary>The program behind a process, also shortly after its end. Unlike Get it adds nothing to the list.</summary>
    internal string ImageOf(int pid)
    {
        string known;
        lock (gate)
            known = live.TryGetValue(pid, out var p) ? p.Image : justEnded.TryGetValue(pid, out var late) ? late.P.Image : "";
        return known.Contains('\\') ? known : Native.ImagePath(pid) is { Length: > 0 } full ? full : known;
    }

    private Proc Named(int pid)
    {
        var p = Get(pid);
        if (pid != 4 && !p.Image.Contains('\\') && Native.ImagePath(pid) is { Length: > 0 } full)
            p.Image = full;
        return p;
    }

    internal void OnSend(int pid, string addr, int port, int size)
    {
        Interlocked.Increment(ref NetEvents);
        // Messiah's own traffic counts here too: it hides nothing about itself.
        if (pid > 0 && size > 0 && !Traffic.IsThisComputer(addr))
            lock (gate)
                Traffic.Add(Named(pid), size, sent: true, home: Rules.IsLocalAddress(addr), System.Net.IPAddress.TryParse(addr, out var to) ? to : null);
        if (pid <= 0 || pid == ownPid || size <= 0)
            return;
        if (Work.Tool(pid) != null && !Rules.IsLocalAddress(addr) && System.Net.IPAddress.TryParse(addr, out var with))
            Work.Talked(pid, with, size, sent: true);
        if (Traffic.IsThisComputer(addr))
            HandsOver(pid, addr, port, size);
        if (!config().CountLocal && Rules.IsLocalAddress(addr))
        {
            // Not a leak, but Windows sharing updates with the computers at home is part of what it does.
            lock (gate)
                if (live.TryGetValue(pid, out var known))
                {
                    Activity.Sent(known, addr, size, home: true);
                    RouterDoors.Talked(pid, known.Image, addr, port);
                }
            return;
        }
        lock (gate)
        {
            var p = Named(pid);
            Activity.Sent(p, addr, size, home: Rules.IsLocalAddress(addr));
            // It did nothing worth keeping until this late packet: now it did.
            if (p is { End: not null, Kept: false })
            {
                p.Kept = true;
                dead.Add(p);
                if (p.Parent is { } parent && !parent.Children.Contains(p))
                    parent.Children.Add(p);
            }
            var where = addr + ":" + port;
            if (p.VisitAt != default)
                SentAfterVisit(p, where, size);
            // An answer on a connection someone else opened: a server, or a peer-to-peer program. After it read your files
            // they may be the answer, so it counts for a leak like anything else sent.
            var served = p.Inbound.ContainsKey(where);
            var first = !served && !p.SentTo.ContainsKey(where);
            if (served)
                p.Served += size;
            else
                p.SentTo[where] = p.SentTo.GetValueOrDefault(where) + size;
            if (first && !Rules.IsLocalAddress(addr) && !config().IsOff("bad-address") && BadList.Match(addr) is { } what)
                OnBadAddress(p, addr, port, what);
            if (!served && !Rules.IsLocalAddress(addr))
                inspector.Sent(p, where);
            var after = false;
            foreach (var a in p.SelfAndAncestors())
            {
                if (!served)
                    a.TreeSent += size;
                if (a.TreeRead == 0)
                    continue; // nothing read yet: this cannot be your files
                after = true;
                a.SentAfter += size;
                if (served)
                    a.ServedAfter += size;
                if (a.SentAfterTo.Count < 200 || a.SentAfterTo.ContainsKey(where))
                    a.SentAfterTo[where] = a.SentAfterTo.GetValueOrDefault(where) + size;
                if (a.SentAfterBy.Count < 200 || a.SentAfterBy.ContainsKey(p.Name))
                    a.SentAfterBy[p.Name] = a.SentAfterBy.GetValueOrDefault(p.Name) + size;
            }
            if (after)
                p.SentAt(p.Name, DateTime.Now, size);
            CheckLeak(p);
        }
    }

    private void OnBadAddress(Proc p, string addr, int port, string what)
    {
        var name = Names.Of(addr);
        bus.Raise(new Signal
        {
            Kind = "bad-address", Severity = Severity.Red,
            Title = T($"{p.Name} праща към опасен адрес"),
            What = T($"{p.Chain()} изпрати данни към {(name != null ? $"{name} ({addr}:{port})" : $"{addr}:{port}")}. Адресът е в списък с известни лоши адреси: {what}."),
            Why = T("Такива адреси се ползват за управление на вредни програми и за изнасяне на откраднати данни. Обикновена програма рядко има работа с тях."),
            Todo = T("Ако не знаеш защо програмата говори с този адрес, блокирай интернета ѝ и я спри. После виж историята ѝ."),
            Key = $"bad-address|{p.KeyProgram}|{addr}",
            Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            Replay = Replay.Of(p, new[] { new Replay.Step(DateTime.Now, "send", p.Name) }, new[] { new Replay.Goal(Names.Label($"{addr}:{port}"), 0) }),
        });
    }

    /// <summary>A program accepted a connection: it is a server, and what it sends back on it is an answer.</summary>
    internal void OnAccept(int pid, string addr, int port)
    {
        Interlocked.Increment(ref NetEvents);
        if (pid <= 4 || pid == ownPid)
            return;
        lock (gate)
        {
            var p = Get(pid);
            if (!p.Image.Contains('\\') && Native.ImagePath(pid) is { Length: > 0 } full)
                p.Image = full;
            if (p.Inbound.Count > 5000)
                p.Inbound.Clear();
            p.Inbound[addr + ":" + port] = DateTime.Now;
            if (!config().CountLocal && Rules.IsLocalAddress(addr))
                return; // this computer or the home network, not the internet (the tests count local ones)
            p.LastInbound = DateTime.Now;
            if (p.InboundFrom.Count > 500)
                p.InboundFrom.Clear();
            p.InboundFrom[addr] = DateTime.Now;
        }
    }

    /// <summary>
    /// A server that people on the internet can reach looked for a secret-looking file (.env, .git-credentials,
    /// id_rsa...). Bots ask every server they find for these. One signal per scan, not one per file:
    /// yellow when none of them exist (nothing got out), red when one does (it may have been sent).
    /// </summary>
    private void Probe(Proc p, string path, bool found)
    {
        if (!p.Serving)
            return; // not a server answering someone: a program that looked for a file that is not there
        if (DateTime.Now - p.ProbeAt > TimeSpan.FromHours(1))
        {
            p.Probes.Clear();
            p.ProbesFound.Clear();
            p.ProbeRaised = null;
        }
        p.ProbeAt = DateTime.Now;
        if (p.Probes.Count < 50 && !p.Probes.Contains(path, StringComparer.OrdinalIgnoreCase))
            p.Probes.Add(path);
        if (found && !p.ProbesFound.Contains(path, StringComparer.OrdinalIgnoreCase))
            p.ProbesFound.Add(path);
        var want = p.ProbesFound.Count > 0 ? Severity.Red : Severity.Yellow;
        // Wait for a few files (or 30 s, see Prune) so the signal tells the whole scan; a file that exists is raised at once.
        if ((p.ProbeRaised == null && (found || p.Probes.Count >= 3)) || (p.ProbeRaised != null && p.ProbeRaised < want))
            RaiseScan(p);
    }

    private void RaiseScan(Proc p)
    {
        var severity = p.ProbesFound.Count > 0 ? Severity.Red : Severity.Yellow;
        p.ProbeRaised = severity;
        var from = p.InboundFrom.Where(kv => DateTime.Now - kv.Value < TimeSpan.FromMinutes(10))
            .OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();
        var asked = string.Join(", ", p.Probes.Take(6).Select(Path.GetFileName)) + (p.Probes.Count > 6 ? T($" и още {p.Probes.Count - 6}") : "");
        var folder = People.Short(Path.GetDirectoryName(p.Probes[0]) ?? "");
        bus.Raise(new Signal
        {
            Kind = "scan", Severity = severity, Learnable = false,
            Title = severity == Severity.Red
                ? T($"Някой от интернет взе файл с ключове от сървъра ти ({p.Name})")
                : T($"Някой от интернет търси пароли в сървъра ти ({p.Name})"),
            What = T($"{p.Name} прие връзки от {string.Join(", ", from.Take(4))}{(from.Count > 4 ? T($" и още {from.Count - 4}") : "")} ") +
                   T($"и потърси в {folder}: {asked}. ") +
                   (severity == Severity.Red
                       ? T($"Съществуват и вероятно са изпратени: {string.Join(", ", p.ProbesFound.Select(People.Short))}.")
                       : T("Нито един от тези файлове не съществува: нищо не е изтекло.")),
            Why = T("Ботове обикалят интернет и питат всеки сървър, който намерят, за забравени .env, ключове и пароли. ") +
                  T($"Щом стигат до {p.Name}, тази програма е отворена към интернет (препратен порт в рутера или публичен адрес)."),
            Todo = severity == Severity.Red
                ? T("Махни тези файлове от папката на сървъра и смени ключовете и паролите в тях. Ако не ти трябва достъп отвън, спри сървъра.")
                : T("Ако не ти трябва достъп до тази програма отвън, спри я или махни препращането на порта в рутера."),
            Key = $"scan|{p.KeyProgram}|{severity}",
            Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
        });
    }

    /// <summary>
    /// Read personal files or secrets, then sent a lot: the shape of data theft. Raised on the nearest process whose
    /// tree did both, in that order. After a red signal only new reads count, so a program that runs for days is
    /// watched again; at most one an hour for a process, unless it reads a new kind of secret.
    /// </summary>
    private void CheckLeak(Proc p)
    {
        var limit = config().LeakKilobytes * 1024L;
        var redFiles = Math.Max(1, config().LeakFiles);
        var chain = p.SelfAndAncestors().ToList();
        var over = chain.FirstOrDefault(a => a.TreeRead > 0 && a.SentAfter >= limit && !a.IsReader);
        if (over == null)
            return;
        // Together with what started it, it went over the limit; the signal names the one that did it.
        var at = over.Nearest();

        var tree = at.Tree().ToList();
        var opened = tree.SelectMany(t => t.Fresh).ToList();
        var fresh = opened.GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => KeyValuePair.Create(g.Key, g.First().Value.Secret)).ToList();
        var secrets = fresh.Where(kv => kv.Value != null).Select(kv => kv.Value!).Distinct().ToList();
        // The same file read by several processes of a program is one file. One that was only opened gave nothing away;
        // a secret counts all the same.
        var telling = Tells;
        var unread = fresh.Where(kv => telling && kv.Value == null && OnlyOpened(tree, kv.Key)).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = fresh.Count == 0 ? 1 : fresh.Count - unread.Count;
        // Even one file can be the important one, so it is always raised. Secrets or many files make it red;
        // one or two files are yellow and never learned silently: only you can say "this is normal".
        // Nobody at the computer: whatever reads your files and sends them out is not you.
        var away = files > 0 && Idle() is { } idle && idle >= Away;
        var severity = away || secrets.Count > 0 || files >= redFiles ? Severity.Red : Severity.Yellow;
        bool Told(Proc a)
        {
            var since = DateTime.Now - a.LeakAt;
            return severity == Severity.Red
                ? a.LeakRaised == Severity.Red && since <= Again && secrets.All(a.LeakSecrets.Contains)
                : a.LeakRaised == Severity.Yellow || (a.LeakRaised == Severity.Red && since <= TimeSpan.FromHours(24));
        }
        if (Told(over) || Told(at))
            return;
        var program = at.KeyProgram;
        var scopes = fresh.Select(kv => (Path: kv.Key, Scope: LeakKey.Scope(kv.Key, kv.Value))).ToList();
        if (store.LeakMarks(program) is { Count: > 0 } marks)
        {
            var normal = scopes.Where(s => LeakKey.Covers(marks, s.Scope, Severity.Red, away)).Select(s => s.Path).ToList();
            if (normal.Count > 0)
            {
                // What you called normal does not count, and does not keep quiet about the rest.
                foreach (var t in tree)
                    foreach (var path in normal)
                        if (t.Fresh.Remove(path))
                            foreach (var a in t.SelfAndAncestors())
                                a.TreeRead = Math.Max(0, a.TreeRead - 1);
                if (normal.Count == fresh.Count)
                    at.CloseIncident();
                else
                    CheckLeak(p);
                return;
            }
            if (severity == Severity.Yellow && scopes.Count > 0 && scopes.All(s => LeakKey.Covers(marks, s.Scope, Severity.Yellow, away)))
            {
                // Counted on: with more files it can still become red.
                foreach (var a in at.SelfAndAncestors())
                    a.LeakRaised ??= Severity.Yellow;
                return;
            }
        }
        var above = over.SentAfter - at.SentAfter;
        var labels = Labels.Apart(over.SelfAndAncestors().Concat(tree).Select(t => t.Image));
        string Called(Proc a) => labels.TryGetValue(a.Image, out var l) ? l.StartsWith(a.Name, StringComparison.OrdinalIgnoreCase) ? l : $"{l} ({a.Name})" : a.Name;

        var sentAfter = at.SentAfter;
        var carried = tree.SelectMany(t => t.Carried).Distinct().ToList();
        var served = at.ServedAfter > sentAfter / 2;
        var dest = at.SentAfterTo.OrderByDescending(kv => kv.Value).Take(3)
            .Select(kv => $"{Names.Label(kv.Key)} – {Rules.Kb(kv.Value)}").ToList();
        var sizes = opened.GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Max(kv => kv.Value.Size), StringComparer.OrdinalIgnoreCase);
        var who = LeakText.Who(opened.Select(kv => (kv.Key, kv.Value.By)), at.SentAfterBy);
        var began = opened.Count > 0 ? opened.Min(o => o.Value.At) : DateTime.MinValue;
        var replay = Replay.Of(at, opened.Select(o => Replay.Open(o.Key, o.Value))
                .Concat(tree.Where(t => t.SentWhen != null).SelectMany(t => t.SentWhen!).SelectMany(s => s.Value.Parts
                    .Where(x => x.At >= began).Select(x => new Replay.Step(x.At, "send", s.Key, Bytes: x.Bytes)))),
            at.SentAfterTo.OrderByDescending(kv => kv.Value).Take(5).Select(kv => new Replay.Goal(Names.Label(kv.Key), kv.Value)));
        if (severity == Severity.Red)
        {
            // One signal for the program and the ones that started it: they do not repeat it one after another.
            foreach (var a in at.SelfAndAncestors())
            {
                a.LeakRaised = Severity.Red;
                a.LeakAt = DateTime.Now;
                a.LeakSecrets.UnionWith(secrets);
                if (a == over)
                    break;
            }
            at.CloseIncident();
        }
        else
            // The files stay counted, so a third one makes it red; the programs above do not repeat the yellow.
            foreach (var a in at.SelfAndAncestors())
                if (a.LeakRaised == null)
                    a.LeakRaised = Severity.Yellow;
                else if (a == at)
                    a.LeakRaised = Severity.Yellow;
        var browser = Rules.Browsers.Contains(at.Name);
        bus.Raise(new Signal
        {
            Kind = "leak", Severity = severity, Learnable = false,
            Title = (severity == Severity.Red ? T($"{Called(at)} изнася данни")
                        : files == 0 ? T($"{Called(at)} изпрати данни след отваряне на твои файлове")
                        : T($"{Called(at)} изпрати данни след четене на твой файл")) +
                    (away ? T(", докато те нямаше") : ""),
            What = LeakText.What(at.Name, at.Chain(Called), LeakText.Measure(fresh, unread, sizes.GetValueOrDefault), sentAfter, dest, who, at.Ai is { } ai ? Called(ai) : null, carried, served, Called(at), above),
            Why = files == 0
                ? T("Отворен файл още не е прочетен: така програмите гледат датата и размера. Казваме ти го, защото може да го прочетат по-късно.")
                : browser
                ? T("Браузърите редовно пращат малко данни и сами. Но може и да е качен твой файл: от теб (прикачен файл, облак) или от нещо друго.")
                : at.Ai != null
                    ? T("ИИ инструментите пращат към своята услуга всичко, което прочетат. Провери дали ти си му дал този файл.")
                    : T("Така изглежда кражба на данни: първо четене на лични файлове, после изпращане навън."),
            Todo = severity == Severity.Red
                ? T("Ако не го правиш ти в момента, блокирай интернета на програмата и я спри. После виж историята ѝ.")
                : T("Ако ти си поискал това (прикачен файл, задача на ИИ), натисни „Това е нормално“. Ако не — спри програмата."),
            Key = LeakKey.Build(program, severity, away, scopes.Select(s => s.Scope)),
            Pid = at.Pid, Process = at.Name, Image = at.Image, Facts = at.Facts(), Replay = replay,
        });
    }

    // --- Guard folders -----------------------------------------------------------------------------

    /// <summary>Windows did not let a program into a locked folder. Nothing was read, so nothing is stopped.</summary>
    internal void OnRefused(Proc p, GuardFolder folder)
    {
        if (p.Pid == 4 || guard.Allowed(p) || folder.Allows(p.Image))
            return;
        var once = folder.Path + "|refused";
        if (DateTime.Now - p.GuardAt.GetValueOrDefault(once) <= Again)
            return;
        p.GuardAt[once] = DateTime.Now;
        bus.Raise(new Signal
        {
            Kind = "guard", Severity = Severity.Yellow,
            Title = T($"{p.Name} не беше пусната в заключена папка"),
            What = T($"{p.Chain()} опита да отвори {People.Short(folder.Path)}. Папката е заключена и нищо не е прочетено."),
            Why = T("Ключалката свърши работа. Но е добре да знаеш кой е опитал."),
            Todo = T("Ако ти си искал да влезеш, отключи папката за малко от Настройки → Защитени папки. Ако не познаваш програмата, провери я."),
            Key = $"guard|{p.KeyProgram}|{folder.Path.ToLowerInvariant()}|refused",
            Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
        });
    }

    internal void OnGuard(Proc p, string path, GuardFolder folder, bool bait)
    {
        // System (pid 4) is Windows itself reading for others (the disk cache, Defender, indexing): it says nothing
        // about which program wanted the file, and it cannot be stopped.
        if (p.Pid == 4)
            return;
        p.Entered.Add(folder.Path);
        if (p.Killed || guard.Allowed(p) || folder.Allows(p.Image))
            return;
        var once = folder.Path + (bait ? "|bait" : "");
        if (DateTime.Now - p.GuardAt.GetValueOrDefault(once) <= Again)
            return;
        p.GuardAt[once] = DateTime.Now;
        var stopped = "";
        // The Windows updater reads every disk before an upgrade. It is written down, not stopped and not red:
        // stopping it is what broke an upgrade once.
        var setup = Rules.IsWindowsSetup(p.Image);
        if (setup)
            stopped = T(" Това е обновяването на Windows: не е спряно.");
        else if (folder.Kill)
        {
            // Without its path a program may be a part of Windows: stopping that can stop the computer.
            if (Rules.Untouchable.Contains(p.Name) && (p.Genuine || p.ImageGuessed || !p.Image.Contains('\\')))
                stopped = T(" Процесът е част от Windows или Messiah и не е спрян.");
            else
            {
                p.Killed = Native.Kill(p.Pid);
                stopped = p.Killed ? T(" Процесът е спрян.") : T(" Процесът не можа да бъде спрян.");
            }
        }
        bus.Raise(new Signal
        {
            Kind = bait ? "bait" : "guard", Severity = setup ? Severity.Yellow : Severity.Red,
            Title = bait ? T($"{p.Name} отвори стръвта в защитена папка") : T($"{p.Name} влезе в защитена папка"),
            What = T($"{p.Chain()} отвори {(bait ? T("файла-стръв ") : "")}{People.Short(path)}.{stopped}"),
            Why = bait
                ? T("Никой не отваря този файл нарочно. Програма, която го отвори, чете всичко в папката.")
                : T("Ти си казал, че програмите нямат работа в тази папка."),
            Todo = setup
                ? T("Нищо: преди голямо обновяване Windows преглежда всички дискове за програми, които няма да работят след него.")
                : T("Ако си бил ти (например отворил си файла), добави програмата в позволените. Ако не — не я пускай отново."),
            Key = $"{(bait ? "bait" : "guard")}|{p.KeyProgram}|{folder.Path.ToLowerInvariant()}",
            Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
            Replay = Replay.Of(p, new[] { new Replay.Step(DateTime.Now, "guard", p.Name, People.Short(folder.Path), 1, File: Path.GetFileName(path)) }),
        });
    }

    // What Windows itself keeps in a folder about how it looks.
    private static bool OfTheFolder(string path) =>
        Path.GetFileName(path).ToLowerInvariant() is "desktop.ini" or "thumbs.db";

    /// <summary>Explorer sends a few KB a day. More, soon after it read files in a guarded folder, may be these files.</summary>
    internal const long ExplorerYellow = 30 * 1024, ExplorerRed = 100 * 1024;
    internal static readonly TimeSpan AfterVisit = TimeSpan.FromMinutes(30);

    /// <summary>An allowed program read a file in a guarded folder.</summary>
    internal void Visited(Proc p, string path, string folder)
    {
        lock (gate)
        {
            Visits.Count(folder, p.Image, path, DateTime.Now);
            // The others that read for a living send by nature (sync, antivirus); any other program is followed as always.
            if (!p.Name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || !p.Genuine)
                return;
            FlushUdp(); // sent before this read
            if (DateTime.Now - p.VisitAt > AfterVisit)
            {
                p.VisitFiles.Clear();
                p.VisitSent.Clear();
                p.VisitTold = null;
            }
            p.VisitAt = DateTime.Now;
            if (p.VisitFiles.Count < 5000)
                p.VisitFiles.Add(path);
            p.VisitFolder = folder;
        }
    }

    private void SentAfterVisit(Proc p, string where, int size)
    {
        if (DateTime.Now - p.VisitAt > AfterVisit)
        {
            p.VisitAt = default;
            return;
        }
        if (p.VisitSent.Count < 200 || p.VisitSent.ContainsKey(where))
            p.VisitSent[where] = p.VisitSent.GetValueOrDefault(where) + size;
        var sent = p.VisitSent.Values.Sum();
        Severity? now = sent >= ExplorerRed ? Severity.Red : sent >= ExplorerYellow ? Severity.Yellow : null;
        if (now is not { } severity || p.VisitTold >= severity)
            return;
        p.VisitTold = severity;
        var most = p.VisitSent.MaxBy(s => s.Value);
        bus.Raise(new Signal
        {
            Kind = "guard", Severity = severity,
            Title = T("Explorer изпрати данни, след като чете в защитена папка"),
            What = T($"През explorer.exe са прочетени {p.VisitFiles.Count} файла от {People.Short(p.VisitFolder)}. До половин час след това той изпрати {Rules.Kb(sent)} в интернет, най-много към {Names.Label(most.Key)}.") +
                   T($"\n\nПоследно прочетени:\n• {string.Join("\n• ", p.VisitFiles.TakeLast(5).Reverse().Select(People.Short))}"),
            Why = T("Обикновено Explorer изпраща само по няколко KB на ден. Вредна добавка вътре в него изглежда точно като теб, затова папката не може да я спре."),
            Todo = T("Ако в момента качваш файлове през Explorer (облак, мрежово място), няма проблем. Ако не, изключи интернета и провери компютъра с антивирусната си програма."),
            Key = $"guard-sent|{p.VisitFolder.ToLowerInvariant()}|{severity}", // a yellow one must not hold back the red
            Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
        });
    }

    // --- For the window ------------------------------------------------------------------------------

    /// <summary>Windows itself is one circle: its kernel and its many services.</summary>
    private static bool IsWindowsItself(Proc p) =>
        p.Pid == 4 || p.Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) && Rules.IsWindows(p.Image);

    private readonly DateTime watchingSince = DateTime.Now;

    /// <summary>
    /// What one circle of the start page did with your files, asked when it is pressed. Only its processes that run
    /// now, and only since the guard sees them: the answer says since when.
    /// </summary>
    internal Picture.Touched Touched(string id)
    {
        var personal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var last = new List<(DateTime At, string Path)>();
        var secrets = new HashSet<string>();
        var entered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var users = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime? since = null;
        var uncounted = false;
        lock (gate)
            foreach (var p in live.Values)
            {
                if (p.Pid == ownPid || p.Pid != 4 && p.Image.Length == 0 || (IsWindowsItself(p) ? "windows" : Traffic.KeyOf(p)) != id)
                    continue;
                personal.UnionWith(p.Personal);
                last.AddRange(p.LastPersonal);
                secrets.UnionWith(p.Secrets.Values); // by name: one browser keeps its cookies in several files
                entered.UnionWith(p.Entered);
                uncounted |= p.IsReader;
                var from = p.Start > watchingSince ? p.Start : watchingSince;
                if (since == null || from < since)
                    since = from;
                if (Rules.Shared.Contains(p.Name) && UserOf(p) is { } user)
                    users.Add(user);
            }
        var guards = config().Guards.Where(g => g.Path.Length >= 3).ToList();
        var folders = personal.GroupBy(f => Path.GetDirectoryName(f) ?? f, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        return new Picture.Touched
        {
            Personal = personal.Count,
            PersonalFolders = folders.Take(Picture.MostFolders).Select(g => new Picture.FolderCount(People.Short(g.Key), g.Count())).ToList(),
            MoreFolders = Math.Max(0, folders.Count - Picture.MostFolders),
            PersonalLast = last.OrderByDescending(f => f.At).DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Take(Picture.LastFiles)
                .Select(f => new Picture.LastFile(Path.GetFileName(f.Path), People.Short(f.Path), f.At.ToString("O"))).ToList(),
            Secrets = secrets.Count, SecretNames = secrets.Order(StringComparer.CurrentCulture).ToList(), Uncounted = uncounted, Since = since?.ToString("O"),
            Entered = entered.Where(e => guards.Any(g => g.Path.Equals(e, StringComparison.OrdinalIgnoreCase))).Order().ToList(),
            Guards = guards.Count, Paused = guards.Count(g => g.Paused),
            Users = users.Select(Labels.Of).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList(),
        };
    }

    /// <summary>The names of the passwords and keys each running program opened ("the cookies of Firefox"), by program.</summary>
    internal Dictionary<string, List<string>> SecretNames()
    {
        lock (gate)
            return live.Values.Where(p => p.Secrets.Count > 0 && p.Image.Length > 0).GroupBy(p => Traffic.KeyOf(p))
                .ToDictionary(g => g.Key, g => g.SelectMany(p => p.Secrets.Values).Distinct().Order(StringComparer.CurrentCulture).Take(20).ToList());
    }

    /// <summary>Which running programs have been in a guarded folder.</summary>
    internal List<(string Folder, string Image)> EnteredNow()
    {
        lock (gate)
            return live.Values.Where(p => p.Image.Length > 0 && p.Pid != ownPid).SelectMany(p => p.Entered.Select(f => (f, p.Image))).ToList();
    }

    /// <summary>The program that a shared part works for: the first one above it that is something else.</summary>
    private string? UserOf(Proc p)
    {
        var cur = p;
        for (var depth = 0; depth < 12; depth++)
        {
            // One that was running before the guard may be listed before the one that started it. A number that now
            // belongs to a younger process is not its parent.
            var up = cur.Parent ?? (live.TryGetValue(cur.ParentPid, out var older) && older.Start <= cur.Start ? older : null);
            if (up == null || up == cur || up.Image.Length == 0)
                return null;
            if (!Rules.Shared.Contains(up.Name))
                return up.IsRoot ? null : up.Image;
            cur = up;
        }
        return null;
    }

    /// <summary>The running programs that did something, the busiest first, for the start page.</summary>
    internal List<Picture.Dot> Dots(IReadOnlyDictionary<string, long> blocks)
    {
        var dots = new Dictionary<string, Picture.Dot>();
        lock (gate)
        {
            var now = DateTime.Now;
            foreach (var p in live.Values)
            {
                if (p.Pid == ownPid || p.Pid != 4 && p.Image.Length == 0)
                    continue;
                var blocked = blocks.TryGetValue(p.Image, out var id);
                if (!blocked && !p.Acted && p.TrafficKey.Length == 0)
                    continue;
                var key = Traffic.KeyOf(p);
                var windows = IsWindowsItself(p);
                var name = windows ? "windows" : key;
                if (!dots.TryGetValue(name, out var d))
                    dots[name] = d = new Picture.Dot { Id = name, Name = windows ? "Windows" : p.Name };
                if (!d.Keys.Contains(key))
                {
                    d.Keys.Add(key);
                    var (sent, received, busy) = Traffic.PulseOf(key);
                    d.Sent += sent;
                    d.Received += received;
                    d.Busy += busy;
                }
                d.Running++;
                d.Personal += p.Personal.Count;
                d.Secrets += p.Secrets.Count;
                d.Ai ??= p.Ai?.Name;
                if (blocked)
                    d.Blocked = id;
                if (p.RecentPersonal.Count > 0 && now - p.RecentPersonal.Last() < TimeSpan.FromMinutes(2))
                    d.Busy += 1_000_000;
                // The process whose story is opened: the one that sent the most.
                if (p.TreeSent > d.Weight)
                {
                    d.Weight = p.TreeSent;
                    (d.Pid, d.Start, d.Image) = (p.Pid, p.Start.ToString("O"), p.Image);
                }
            }
        }
        var shown = dots.Values.Where(d => d.Sent + d.Received + d.Personal + d.Secrets > 0 || d.Blocked != null)
            .OrderByDescending(d => d.Busy).ThenByDescending(d => d.Sent + d.Received).ToList();
        var labels = Labels.Apart(shown.Where(d => d.Id != "windows").Select(d => d.Image));
        foreach (var d in shown)
            d.Label = labels.GetValueOrDefault(d.Image);
        return shown;
    }

    public List<Dictionary<string, object?>> Programs()
    {
        lock (gate)
        {
            return live.Values.Concat(dead)
                .Where(p => p.Acted && p.Pid != ownPid)
                .Select(p => Describe(p, full: false))
                .OrderByDescending(d => (long)d["sent"]! + 1_000_000L * (int)d["secrets"]! + 10_000L * (int)d["personal"]!)
                .Take(300).ToList();
        }
    }

    /// <summary>
    /// Processes of the last half hour that match a search: by name or path, by an address or site they talked to,
    /// or by a file they read or changed. Each says why it matched.
    /// </summary>
    public List<Dictionary<string, object?>> Search(string q)
    {
        bool Has(string? s) => s != null && s.Contains(q, StringComparison.OrdinalIgnoreCase);
        lock (gate)
        {
            var found = new List<Dictionary<string, object?>>();
            foreach (var p in live.Values.Concat(dead))
            {
                if (p.Pid == ownPid)
                    continue;
                string? why = Has(p.Name) || Has(p.Image) ? "" : null;
                if (why == null)
                    foreach (var where in p.SentTo.Keys.Concat(p.InboundFrom.Keys))
                    {
                        var name = Names.Of(where.Contains(':') && where.Count(c => c == ':') == 1 ? where[..where.LastIndexOf(':')] : where);
                        if (Has(where) || Has(name))
                        {
                            why = T("връзка: ") + (name != null ? $"{name} ({where})" : where);
                            break;
                        }
                    }
                why ??= p.Personal.Concat(p.Secrets.Keys).Concat(p.Changed).Concat(p.Deleted).FirstOrDefault(Has) is { } file ? T("файл: ") + People.Short(file) : null;
                if (why == null && Has(p.CommandLine))
                    why = T("команда");
                if (why == null || (!p.Acted && why == "" && p.End != null))
                    continue;
                var d = Describe(p, full: false);
                d["why"] = why;
                found.Add(d);
                if (found.Count >= 100)
                    break;
            }
            return found.OrderByDescending(d => (string)d["start"]!).ToList();
        }
    }

    /// <summary>Everything Messiah knows about one process (alive or recently ended).</summary>
    public Dictionary<string, object?>? Story(int pid, string? start)
    {
        lock (gate)
        {
            var p = live.Values.Concat(dead).FirstOrDefault(x => x.Pid == pid && (start == null || x.Start.ToString("O") == start));
            return p == null ? null : Describe(p, full: true);
        }
    }

    private static Dictionary<string, object?> Describe(Proc p, bool full)
    {
        var sent = p.SentTo.GroupBy(kv => kv.Key).Select(g => (Where: g.Key, Bytes: g.Sum(kv => kv.Value)))
            .OrderByDescending(x => x.Bytes).ToList();
        var d = new Dictionary<string, object?>
        {
            ["pid"] = p.Pid, ["name"] = p.Image.Length > 0 || p.Pid == 4 ? p.Name : T("непозната програма"), ["image"] = p.Image, ["start"] = p.Start.ToString("O"),
            ["end"] = p.End?.ToString("O"), ["parent"] = p.Parent?.Chain(), ["ai"] = p.Ai?.Name,
            ["sent"] = sent.Sum(x => x.Bytes), ["places"] = sent.Count,
            ["personal"] = p.Personal.Count, ["secrets"] = p.Secrets.Count,
            ["changed"] = p.Changed.Count, ["deleted"] = p.Deleted.Count, ["killed"] = p.Killed,
        };
        if (!full)
            return d;
        var tree = p.Tree().ToList();
        d["command"] = Rules.Cut(p.CommandLine, 2000);
        d["children"] = tree.Skip(1).Select(t => new Dictionary<string, object?>
        {
            ["pid"] = t.Pid, ["name"] = t.Name, ["command"] = Rules.Cut(t.CommandLine, 300),
        }).Take(50).ToList();
        d["sentTo"] = sent.Take(20).Select(x => new Dictionary<string, object?> { ["where"] = x.Where, ["name"] = Names.Of(x.Where[..Math.Max(0, x.Where.LastIndexOf(':'))]), ["bytes"] = x.Bytes }).ToList();
        d["personalFolders"] = Proc.Folders(tree.SelectMany(t => t.Personal), 8);
        d["secretList"] = tree.SelectMany(t => t.Secrets).Select(kv => $"{People.Short(kv.Key)} ({kv.Value})").Distinct().Take(20).ToList();
        d["changedFolders"] = Proc.Folders(tree.SelectMany(t => t.Changed), 8);
        d["deletedFolders"] = Proc.Folders(tree.SelectMany(t => t.Deleted), 8);
        d["treeSent"] = p.TreeSent;
        return d;
    }

    public (int Live, int Kept) Counts()
    {
        lock (gate) return (live.Count, dead.Count);
    }

    /// <summary>Every process still held in memory, for the tests: the lists and everything hanging from them.</summary>
    /// <summary>"This is normal", for the tests.</summary>
    internal void Normal(string key) => store.MarkNormal(key, "user");

    /// <summary>The newest running copy of a program.</summary>
    internal Proc? FindByImage(string image)
    {
        lock (gate) return live.Values.Where(p => p.Image.Equals(image, StringComparison.OrdinalIgnoreCase)).MaxBy(p => p.Start);
    }

    /// <summary>How much it and what it started have sent out of the home network, and where the most went.</summary>
    internal (long Bytes, string To) SentOut(Proc p)
    {
        lock (gate)
        {
            var out_ = p.Tree().SelectMany(t => t.SentTo).Where(kv => !Rules.IsLocalAddress(kv.Key[..kv.Key.LastIndexOf(':')])).ToList();
            return (out_.Sum(kv => kv.Value), out_.Count == 0 ? "" : Names.Label(out_.MaxBy(kv => kv.Value).Key));
        }
    }

    internal Proc? Find(int pid)
    {
        lock (gate) return live.GetValueOrDefault(pid);
    }

    /// <summary>Every process still held in memory, for the tests: the lists and everything hanging from them.</summary>
    internal int Held()
    {
        lock (gate) return live.Values.Concat(dead).SelectMany(p => p.Tree()).Distinct().Count();
    }

    /// <summary>Stories of processes still running that did something, for a clean shutdown.</summary>
    public void SaveOpenStories()
    {
        lock (gate)
            foreach (var p in live.Values.Where(p => p.Acted))
                store.AddStory(p.Pid, p.Image, p.Story(T("още работи")));
    }
}
