using System.Text;

namespace Messiah.Core;

/// <summary>What one process did. Kept for a while after it exits, so short scripts are not lost.</summary>
internal sealed class Proc
{
    public int Pid;
    public int ParentPid;
    public string Image = "";
    /// <summary>The path came from the command line (the process was gone already), which its starter can write as it likes.</summary>
    public bool ImageGuessed;
    public string CommandLine = "";
    /// <summary>What its traffic is counted under (see Traffic), and the path that was worked out from.</summary>
    public string TrafficKey = "";
    public string? TrafficImage;
    public DateTime Start;
    public DateTime? End;
    public Proc? Parent;
    public readonly List<Proc> Children = new();

    /// <summary>The nearest AI tool among itself and its ancestors, if any.</summary>
    public Proc? Ai;
    /// <summary>The AI tool its work is counted for (see AiWork). A browser an AI tool only opened works for you.</summary>
    public string? AiTool;
    private string? folder;
    /// <summary>The folder it works in, asked once when first needed.</summary>
    public string Folder { get => folder ??= Native.WorkingFolder(Pid); set => folder = value; }

    private string? project;
    /// <summary>The project it works in, "" when its folder is none. Two jobs of one AI tool are told apart by it.</summary>
    public string Project => project ??= Folder is { Length: > 3 } f ? Projects.RootOf(Path.Combine(f.TrimEnd('\\'), "x"), Array.Empty<string>(), new()) ?? "" : "";

    public readonly HashSet<string> Personal = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Secrets = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Created = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folders where it just renamed a file it made itself (a download: name.tmp → name.txt), and when.</summary>
    public readonly Dictionary<string, DateTime> OwnRenamed = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Changed = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Deleted = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, long> SentTo = new();
    public readonly Queue<DateTime> RecentPersonal = new();
    /// <summary>The last of them by name, for the panel. Only in memory.</summary>
    public readonly Queue<(DateTime At, string Path)> LastPersonal = new();
    public readonly Queue<DateTime> RecentChanges = new();
    /// <summary>Deleted outside the personal folders, where it may be a project: the last ones, until they are looked at.</summary>
    public readonly Queue<(DateTime At, string Path)> RecentGone = new();
    public readonly HashSet<string> GoneRoots = new(StringComparer.OrdinalIgnoreCase);
    public DateTime GoneLookAt;
    public readonly Dictionary<string, DateTime> GoneToldAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sent by this process and everything it started, since it began.</summary>
    public long TreeSent;

    // The incident still open, for this process and everything it started: files read and not yet in a red leak
    // signal, and what was sent after the first of them. What was sent before a file was read cannot hold it.
    public int TreeRead;
    public long SentAfter;
    public readonly Dictionary<string, long> SentAfterTo = new();
    /// <summary>Who sent it: program name → bytes. The one a signal names is often only the one that started them.</summary>
    public readonly Dictionary<string, long> SentAfterBy = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>When it sent, during the open incident, itself and the ended ones it started. For the replay.</summary>
    public Dictionary<string, Sends>? SentWhen;

    public void SentAt(string by, DateTime at, long bytes)
    {
        SentWhen ??= new(StringComparer.OrdinalIgnoreCase);
        if (!SentWhen.TryGetValue(by, out var sends))
        {
            if (SentWhen.Count >= 20)
                return;
            SentWhen[by] = sends = new Sends();
        }
        sends.Add(at, bytes);
    }

    /// <summary>The files of the open incident this process read itself (or a child that is forgotten).</summary>
    public readonly Dictionary<string, Opened> Fresh = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Of the open incident: how your files came to it from another program (an archive, a copy, handed over).</summary>
    public readonly HashSet<string> Carried = new();
    /// <summary>Of SentAfter: what others took by connecting to it themselves.</summary>
    public long ServedAfter;
    /// <summary>Your files it opened, by name alone: a new file with the same name is probably a copy.</summary>
    public readonly Dictionary<string, string> ByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Of the files counted for a leak: true when it was read, false when it was closed without reading. Not here: not known, so read.</summary>
    public readonly Dictionary<string, bool> Contents = new(StringComparer.OrdinalIgnoreCase);

    public void Noticed(string path)
    {
        if (ByName.Count < 5000)
            ByName[Path.GetFileName(path)] = path;
    }

    /// <summary>The strongest leak signal raised, and when (yellow can still grow into red).</summary>
    public Severity? LeakRaised;
    public DateTime LeakAt;
    /// <summary>Kinds of secrets already in a leak signal: a new kind is raised at once.</summary>
    public readonly HashSet<string> LeakSecrets = new();

    // When each kind of signal was last raised: a program that runs for days is not silent after the first one.
    public DateTime SweepAt, ChangeAt;
    public readonly Dictionary<string, DateTime> SecretAt = new();
    public bool Killed;
    /// <summary>What was dangerous in its command, if anything.</summary>
    public string? Danger;
    /// <summary>Which of Windows' own activities this is ("" for none, null until worked out).</summary>
    public string? Activity;
    public readonly Dictionary<string, DateTime> GuardAt = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Guarded folders in which it opened something, allowed or not.</summary>
    public readonly HashSet<string> Entered = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Only for Explorer: what it read in a guarded folder in the last half hour, and what it sent since.</summary>
    public readonly HashSet<string> VisitFiles = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, long> VisitSent = new();
    public string VisitFolder = "";
    public DateTime VisitAt;
    public Severity? VisitTold;
    /// <summary>Ended, but still shown for half an hour.</summary>
    public bool Kept;

    private string? trustedFor;
    private bool trusted;
    /// <summary>Really the program its name says (see Trust). Worked out when first needed.</summary>
    public bool Genuine
    {
        get
        {
            if (trustedFor != Image)
            {
                trusted = !ImageGuessed && Trust.Genuine(Image);
                trustedFor = Image;
            }
            return trusted;
        }
    }

    /// <summary>Reads personal files for a living (search, antivirus, sync).</summary>
    public bool IsReader => Pid == 4 || (Rules.Readers.Contains(Name) && Genuine);
    public bool IsRoot => Pid == 4 || (Rules.Roots.Contains(Name) && Genuine);

    // A server: connections it accepted (remote ip:port) and what it sent back on them, which is an answer, not a leak.
    public readonly Dictionary<string, DateTime> Inbound = new();
    public readonly Dictionary<string, DateTime> InboundFrom = new();
    public DateTime LastInbound;
    public long Served;
    // Files asked of it from outside that look like secrets (a scan): their paths, and which of them exist.
    public readonly List<string> Probes = new();
    public readonly List<string> ProbesFound = new();
    public DateTime ProbeAt;
    public Severity? ProbeRaised;

    /// <summary>Accepted a connection from the internet in the last two minutes.</summary>
    public bool Serving => DateTime.Now - LastInbound < TimeSpan.FromMinutes(2);

    public string Name => Image.Length > 0 ? Path.GetFileName(Image) : (Pid == 4 ? "System" : "?");
    public string KeyImage => Image.ToLowerInvariant();
    /// <summary>For "this is normal" on what a program did: the program, and for python.exe and the like also which script.</summary>
    public string KeyProgram => ScriptId.Key(Image, CommandLine, Pid, Start);
    public bool Acted => Personal.Count + Secrets.Count + Changed.Count + Deleted.Count + SentTo.Count + Probes.Count > 0;

    /// <summary>Ancestors up to (not including) the processes at the top of everyone's tree.</summary>
    public IEnumerable<Proc> SelfAndAncestors()
    {
        var depth = 0;
        for (var cur = this; cur != null && depth < 12; cur = cur.Parent, depth++)
        {
            if (depth > 0 && cur.IsRoot)
                yield break;
            yield return cur;
        }
    }

    /// <summary>
    /// Forgets an ended process: its parent lets go of it, and takes over what it read in an incident still open.
    /// An ended parent that was only waiting for its children goes with it. Without this a program that runs for
    /// days would hold every process it ever started.
    /// </summary>
    public void Detach()
    {
        for (var p = this; p is { End: not null, Kept: false, Children.Count: 0, Parent: { } parent }; p = parent)
        {
            if (!parent.Children.Remove(p))
                return;
            if (!parent.IsRoot)
                foreach (var (path, opened) in p.Fresh)
                {
                    var unread = p.Contents.TryGetValue(path, out var read) && !read;
                    if (!unread)
                        parent.Contents[path] = true;
                    else if (!parent.Fresh.ContainsKey(path))
                        parent.Contents.TryAdd(path, false);
                    parent.Remember(path, opened);
                }
            if (!parent.IsRoot && parent.TreeRead > 0 && p.SentWhen != null)
                foreach (var (by, sends) in p.SentWhen)
                    foreach (var (at, bytes) in sends.Parts)
                        parent.SentAt(by, at, bytes);
            if (!parent.IsRoot && parent.Carried.Count < 20)
                parent.Carried.UnionWith(p.Carried);
        }
    }

    /// <summary>What kind of secret a file is (null for a personal file) and the program that opened it.</summary>
    internal readonly record struct Opened(string? Secret, string By, DateTime At, long? Size = null);

    // The size is taken at once: a temporary file may be gone when the signal is written.
    public void Remember(string path, string? secret) =>
        Remember(path, new Opened(secret, Name, DateTime.Now, Fresh.Count < LeakText.Measured || secret != null ? LeakText.SizeOf(path) : null));

    internal void Remember(string path, Opened opened)
    {
        // Opened again: the first time is the one that counts.
        if (Fresh.TryGetValue(path, out var had) && had.At < opened.At)
            opened = opened with { At = had.At };
        if (Fresh.Count < 5000 || opened.Secret != null)
            Fresh[path] = opened;
    }

    private static void Subtract(Dictionary<string, long> from, Dictionary<string, long> told)
    {
        foreach (var (key, bytes) in told)
            if (from.TryGetValue(key, out var had))
                if (had > bytes)
                    from[key] = had - bytes;
                else
                    from.Remove(key);
    }

    /// <summary>
    /// The program nearest to what happened: the lowest one below this that holds everything read and most of what was
    /// sent. A program that only started it is not the one to name.
    /// </summary>
    public Proc Nearest()
    {
        var at = this;
        while (at.Children.FirstOrDefault(c => c.TreeRead > 0 && c.TreeRead >= at.TreeRead && c.SentAfter * 2 > at.SentAfter && !c.IsReader) is { } next)
            at = next;
        return at;
    }

    /// <summary>What a red signal has told is done: only new reads count from here on.</summary>
    public void CloseIncident()
    {
        var (read, sent) = (TreeRead, SentAfter);
        foreach (var a in SelfAndAncestors().Skip(1))
        {
            a.TreeRead = Math.Max(0, a.TreeRead - read);
            a.SentAfter = a.TreeRead == 0 ? 0 : Math.Max(0, a.SentAfter - sent);
            a.ServedAfter = Math.Min(a.ServedAfter, a.SentAfter);
            Subtract(a.SentAfterTo, SentAfterTo);
            Subtract(a.SentAfterBy, SentAfterBy);
            if (a.TreeRead == 0)
            {
                a.SentAfterTo.Clear();
                a.SentAfterBy.Clear();
            }
        }
        foreach (var t in Tree())
        {
            t.TreeRead = 0;
            t.SentAfter = 0;
            t.ServedAfter = 0;
            t.Carried.Clear();
            t.SentAfterTo.Clear();
            t.SentAfterBy.Clear();
            t.SentWhen = null;
            t.Fresh.Clear();
            t.Contents.Clear();
        }
    }

    /// <summary>Keeps the lists of a program that runs for weeks from growing without end.</summary>
    public void Trim()
    {
        const int max = 20_000;
        foreach (var set in new[] { Personal, Created, Changed, Deleted })
            if (set.Count > max)
                set.Clear();
        if (Secrets.Count > max)
            Secrets.Clear();
        if (Contents.Count > max)
            Contents.Clear();
        if (ByName.Count >= 5000)
            ByName.Clear();
        if (OwnRenamed.Count > 1000)
            OwnRenamed.Clear();
        if (SentTo.Count > 5000)
            foreach (var where in SentTo.OrderBy(kv => kv.Value).Take(2500).Select(kv => kv.Key).ToList())
                SentTo.Remove(where);
    }

    public IEnumerable<Proc> Tree()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var t in c.Tree())
                yield return t;
    }

    public string Chain() => Chain(p => p.Name);

    public string Chain(Func<Proc, string> called)
    {
        var names = new List<string>();
        for (var cur = this; cur != null && names.Count < 5; cur = cur.Parent)
            names.Add(called(cur));
        names.Reverse();
        return string.Join(" → ", names);
    }

    public Dictionary<string, string> Facts() => new()
    {
        ["процес"] = $"{Name} ({Pid})",
        ["път"] = Image,
        ["команда"] = Rules.Cut(CommandLine, 400),
        ["пуснат от"] = Parent?.Chain() ?? T("(непознат)"),
        ["ИИ инструмент"] = Ai?.Name ?? "",
        ["работи в"] = Ai?.Project ?? "",
    };

    public string Story(string why)
    {
        var tree = Tree().ToList();
        var sb = new StringBuilder();
        sb.AppendLine(T($"── История: {Name} ({Pid}) {why} ──"));
        sb.AppendLine(T($"   Пуснат от: {Parent?.Chain() ?? T("(непознат)")}"));
        if (Ai != null && Ai != this) sb.AppendLine(T($"   ИИ:        пуснат (пряко или не) от {Ai.Name}"));
        if (CommandLine.Length > 0) sb.AppendLine(T($"   Команда:   {Rules.Cut(CommandLine, 300)}"));
        sb.AppendLine(T($"   Живя:      {((End ?? DateTime.Now) - Start).TotalSeconds:0.0} s"));
        if (tree.Count > 1) sb.AppendLine(T($"   Пусна:     {string.Join(", ", tree.Skip(1).Select(t => t.Name).Distinct())}"));
        Summ(sb, T("Лични файлове"), tree.SelectMany(t => t.Personal));
        Summ(sb, T("Тайни"), tree.SelectMany(t => t.Secrets.Keys));
        Summ(sb, T("Промени"), tree.SelectMany(t => t.Changed));
        Summ(sb, T("Изтри"), tree.SelectMany(t => t.Deleted));
        var sent = tree.SelectMany(t => t.SentTo).GroupBy(kv => kv.Key)
            .Select(g => (Where: g.Key, Bytes: g.Sum(kv => kv.Value))).OrderByDescending(x => x.Bytes).ToList();
        if (sent.Count > 0)
            sb.AppendLine(T($"   Изпрати:   {Rules.Kb(sent.Sum(x => x.Bytes))} към {string.Join("; ", sent.Take(4).Select(x => $"{Names.Label(x.Where)}, {Rules.Kb(x.Bytes)}"))}"));
        var served = tree.Sum(t => t.Served);
        if (served > 0)
            sb.AppendLine(T($"   Отговори:  {Rules.Kb(served)} на връзки отвън от {tree.SelectMany(t => t.InboundFrom.Keys).Distinct().Count()} адреса"));
        return sb.ToString().TrimEnd();
    }

    public static string Folders(IEnumerable<string> paths, int top = 3) =>
        string.Join(", ", paths.GroupBy(x => People.Short(Path.GetDirectoryName(x) ?? x), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Take(top).Select(g => $"{g.Key} ({g.Count()})"));

    private static void Summ(StringBuilder sb, string label, IEnumerable<string> paths)
    {
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count > 0)
            sb.AppendLine(T($"   {label + ":",-14} {list.Count} · {Folders(list)}"));
    }
}
