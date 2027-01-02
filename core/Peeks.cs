using System.Collections.Concurrent;

namespace Messiah.Core;

/// <summary>
/// Which programs follow the keyboard, read what another program copied, or film the screen. Windows tells only which
/// program does it: never a key, a text or a picture, so Messiah cannot know them either. Games, chats and programs for
/// shortcuts do this too, so for known programs it is a list to look at. An unknown one is a yellow signal, and a red
/// one if it then sends something to the internet.
/// Not seen: the old ways to film the screen, often also a program that only asks which key is down (Windows tells of some,
/// not of our own try), a program that hides inside a known one, an add-on in the browser.
/// </summary>
internal sealed class Peeks(Store store, SignalBus bus, EtwMonitor etw, Func<Config> config)
{
    public const string Keys = "keys", Copied = "copied", Screen = "screen";
    private const int WaitMs = 3000, MaxWaiting = 10_000, MaxSuspects = 200;
    /// <summary>Read so soon after it was copied, it was not pasted by hand.</summary>
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(1);
    private const int QuickReads = 3;
    /// <summary>Less is the greeting of a connection.</summary>
    internal const long Sent = 1024;

    private sealed class Suspect
    {
        public required string What, Key, Program;
        public required Proc P;
        public long Before;
    }

    private readonly record struct Peek(int Pid, string App, string What, bool Quick, long At);

    private readonly ConcurrentQueue<Peek> waiting = new();
    private readonly Dictionary<(string Program, string What), (string Image, long Times)> counts = new();
    private readonly Dictionary<int, int> quick = new();
    private readonly List<Suspect> suspects = new();
    private readonly object gate = new();
    private DateTime day = DateTime.Today, savedAt = DateTime.UtcNow;
    // Only the listener's thread uses these.
    private DateTime copiedAt;
    private (int Pid, long Number) lastRead;

    /// <summary>An event of Windows' own (Microsoft-Windows-Win32k), from the listener's thread: only remembers it.</summary>
    public void Heard(int id, int from, Func<string, object?> value, DateTime at)
    {
        long N(string name) => value(name) is { } v ? Convert.ToInt64(v) : 0;
        switch (id)
        {
            case 459 or 460:
                copiedAt = at;
                break;
            case 463:
                var read = ((int)N("CallerPid"), N("ClipboardSequenceNumber"));
                // One copied thing is asked for in several forms; that is still one reading.
                if (read.Item1 == (int)N("OwnerPid") || read == lastRead)
                    break;
                lastRead = read;
                Add(read.Item1, Copied, at >= copiedAt && at - copiedAt < Quick);
                break;
            case 1001: // the keyboard (page 1, usage 6), and also while another window is in front
                if (N("UsagePage") == 1 && N("Usage") == 6 && (N("Flags") & 1) == 0 && (N("Flags") & 0x1100) != 0)
                    Add((int)N("ProcessId"), Keys);
                break;
            case 1002: // 13: every key in every window; 2: the same only when it comes from a library, otherwise its own window
                if (N("FilterType") == 13 || N("FilterType") == 2 && value("pstrLib") is string { Length: > 0 })
                    Add(from, Keys);
                break;
            case 1003: // asks again and again which key is down, while another window is in front
                Add((int)N("PID"), Keys);
                break;
        }
    }

    private void Add(int pid, string what, bool quick = false)
    {
        if (pid > 0 && waiting.Count < MaxWaiting)
            waiting.Enqueue(new(pid, "", what, quick, Environment.TickCount64));
    }

    /// <summary>The screen, from the list where Windows also keeps camera and microphone: a path, or the name of a Store app.</summary>
    public void Filmed(string app)
    {
        if (waiting.Count < MaxWaiting)
            waiting.Enqueue(new(0, app, Screen, false, Environment.TickCount64));
    }

    /// <summary>From the guard's loop: finds who it was, warns about unknown ones, and writes the counts every few minutes.</summary>
    public void Save(bool now = false, DateTime? today = null)
    {
        lock (gate)
        {
            while (waiting.TryPeek(out var q) && (now || Environment.TickCount64 - q.At >= WaitMs) && waiting.TryDequeue(out q))
            {
                var p = q.Pid > 0 ? etw.Find(q.Pid) : etw.FindByImage(q.App);
                var image = q.Pid > 0 ? etw.ImageOf(q.Pid) : q.App;
                var key = (Rules.Stable(image), q.What);
                counts[key] = (image, counts.GetValueOrDefault(key).Times + 1);
                if (q.What == Copied)
                {
                    if (quick.Count > 1000)
                        quick.Clear();
                    if (!q.Quick || (quick[q.Pid] = quick.GetValueOrDefault(q.Pid) + 1) < QuickReads)
                        continue;
                }
                if (IsUnknown(image, p))
                    Warn(q.What, image, p);
            }
            foreach (var s in suspects.ToList())
                Watch(s);
            var date = (today ?? DateTime.Now).Date;
            if (!now && date == day && DateTime.UtcNow - savedAt < TimeSpan.FromMinutes(5))
                return;
            if (counts.Count > 0)
                store.AddAsks(day, counts.Select(c => (c.Key.Program, c.Value.Image, c.Key.What, c.Value.Times)));
            counts.Clear();
            day = date;
            savedAt = DateTime.UtcNow;
        }
    }

    /// <summary>Not signed by anyone, or a script: then the signature is of the program that runs it, and says nothing.</summary>
    private static bool IsUnknown(string image, Proc? p) =>
        image.Contains('\\') && (Miner.IsUnsigned(image) ||
            p != null && ScriptId.Runs(p.Name) && p.CommandLine.Length > 0 && ScriptId.Split(p.CommandLine).Count > 1);

    private void Warn(string what, string image, Proc? p)
    {
        var program = p != null ? ScriptId.Key(image, p.CommandLine, p.Pid, p.Start) : image.ToLowerInvariant();
        var key = $"peek|{what}|{Rules.Stable(program)}";
        if (suspects.Any(s => s.Key == key && s.P == p))
            return;
        var name = Path.GetFileName(image);
        bus.Raise(new Signal
        {
            // Not learned silently: a thief may have come before Messiah.
            Kind = "peek", Severity = Severity.Yellow, Learnable = false,
            Title = what == Keys ? T($"{name} следи клавиатурата") : what == Copied ? T($"{name} чете всичко, което копираш") : T($"{name} снима екрана"),
            What = (what == Keys ? T($"{image} следи кои клавиши натискаш, и докато си в друга програма.")
                : what == Copied ? T($"{image} прочете няколко неща веднага щом ги копира в друга програма, без да си ги поставял в нея.")
                : T($"{image} започна да снима екрана.")) + " " + Unknown(p),
            Why = T("Така работят крадците на пароли. Но и игрите и програмите за бързи клавиши и снимки на екрана правят същото. Messiah вижда само коя програма го прави, не и какво пишеш или копираш."),
            Todo = T("Ако ти си я пуснал, натисни „Това е нормално“. Ако не я познаваш, спри я и провери файла ѝ за вируси. Ако после изпрати нещо в интернет, ще дойде червен сигнал."),
            Key = key, Pid = p?.Pid ?? 0, Process = name, Image = image, Facts = p?.Facts() ?? new(),
        });
        if (p == null)
            return;
        if (suspects.Count >= MaxSuspects)
            suspects.RemoveAt(0);
        suspects.Add(new Suspect { What = what, Key = key, Program = name, P = p, Before = etw.SentOut(p).Bytes });
    }

    private static string Unknown(Proc? p) => p != null && ScriptId.Runs(p.Name)
        ? T("Това е скрипт: не се знае кой го е писал.")
        : T("Програмата не е подписана: не се знае кой я е направил.");

    private void Watch(Suspect s)
    {
        var (bytes, to) = etw.SentOut(s.P);
        if (bytes - s.Before < Sent)
        {
            if (etw.Find(s.P.Pid) != s.P)
                suspects.Remove(s);
            return;
        }
        suspects.Remove(s);
        // "This is normal" on the yellow one covers this too: then you know the program.
        if (config().IsOff("peek") || store.IsNormal(s.Key))
            return;
        var sent = Rules.Kb(bytes - s.Before);
        bus.Raise(new Signal
        {
            Kind = "peek", Severity = Severity.Red,
            Title = s.What == Keys ? T($"{s.Program} следи клавиатурата и изпраща данни") : s.What == Copied ? T($"{s.Program} чете копираното и изпраща данни") : T($"{s.Program} снима екрана и изпраща данни"),
            What = T($"{s.P.Image} изпрати {sent} в интернет, след като започна. Най-много към: {to}.") + " " + Unknown(s.P),
            Why = T("Така изнася пароли и съобщения програма, която краде. Какво точно е изпратено, не се вижда. Игра с връзка към интернет би изглеждала по същия начин."),
            Todo = T("Ако не я познаваш, блокирай интернета ѝ и я спри. После смени паролите, които си писал, от друго устройство. Ако е твоя, натисни „Това е нормално“."),
            Key = "peek|sent|" + s.Key["peek|".Length..], Pid = s.P.Pid, Process = s.Program, Image = s.P.Image, Facts = s.P.Facts(),
        });
    }

    /// <summary>For the window: who did what in the last month, and how many times today. With keys, only those programs.</summary>
    public object View(IReadOnlyCollection<string> keys)
    {
        Save(now: true);
        return Asks.List(store, keys, peeks: true);
    }
}
