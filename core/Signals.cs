using System.Text;

namespace Messiah.Core;

internal enum Severity { Gray = 0, Yellow = 1, Red = 2 }

/// <summary>
/// One thing worth knowing. Every signal answers: what happened, why it matters, what to do.
/// The text comes from the rule, not from an AI.
/// </summary>
internal sealed class Signal
{
    public DateTime Time { get; init; } = DateTime.Now;
    public required string Kind { get; init; }
    public required Severity Severity { get; init; }
    public required string Title { get; init; }
    public required string What { get; init; }
    public required string Why { get; init; }
    public required string Todo { get; init; }

    /// <summary>Identifies "the same thing" for dedupe and for "this is normal". Built from stable parts (program path, folder), not pids.</summary>
    public required string Key { get => key; init => key = Pick(value, "bg"); } // the same key whatever the language
    private readonly string key = "";

    /// <summary>Yellow "new thing" signals that the learning period may absorb. Red is never learned.</summary>
    public bool Learnable { get; init; }

    public int Pid { get; init; }
    /// <summary>An AI tool this also concerns, besides the one the process works for.</summary>
    public string? AiTool { get; init; }
    public string Process { get; init; } = "";
    public string Image { get; init; } = "";
    public Dictionary<string, string> Facts { get; init; } = new();
    /// <summary>How it came to this, to be shown again; null when there is nothing to show.</summary>
    public Replay? Replay { get; init; }

    /// <summary>The same signal with another severity.</summary>
    public Signal As(Severity severity) => new()
    {
        Time = Time, Kind = Kind, Severity = severity, Title = Title, What = What, Why = Why, Todo = Todo, Key = key,
        Learnable = Learnable, Pid = Pid, Process = Process, Image = Image, Facts = Facts, AiTool = AiTool, Replay = Replay,
    };

    public static string SeverityName(Severity s) => s switch
    {
        Severity.Red => T("ЧЕРВЕНО"),
        Severity.Yellow => T("ЖЪЛТО"),
        _ => T("СИВО"),
    };
}

/// <summary>Takes signals from every rule: drops what is normal here, learns during the first days, dedupes, stores and prints.</summary>
internal sealed class SignalBus
{
    private static readonly TimeSpan Repeat = TimeSpan.FromMinutes(10), RepeatLog = TimeSpan.FromHours(1);

    /// <summary>"An AI tool ran Python" is only for the history: once an hour for each tool and program is enough.</summary>
    private static TimeSpan RepeatOf(string kind) => kind == "ai-script" ? RepeatLog : Repeat;
    private readonly Store store;
    private readonly Func<Config> config;
    private readonly Dictionary<string, DateTime> recent = new();
    private readonly object gate = new();
    private StreamWriter? log;
    private DateTime logDay;

    public Store Store => store;
    public Upgrade Upgrade { get; }
    /// <summary>A yellow or red signal was shown: its number and the signal.</summary>
    public Action<long, Signal>? Raised;
    public Config CurrentConfig => config();

    public SignalBus(Store store, Func<Config> config)
    {
        this.store = store;
        this.config = config;
        Upgrade = new Upgrade(store);
        if (store.GetState("installedAt") == null)
            store.SetState("installedAt", DateTime.Now.ToString("O"));
    }

    public bool Learning
    {
        get
        {
            var since = store.GetState("installedAt");
            return since != null && DateTime.Now - DateTime.Parse(since) < TimeSpan.FromDays(config().LearningDays);
        }
    }

    public void Raise(Signal s)
    {
        if (config().IsOff(s.Kind))
            return;
        lock (gate)
        {
            if (store.IsNormal(s.Key))
                return;
            // Camera and microphone: every use counts. A second of camera to take a photo right after a call
            // must not hide behind the call's signal; programs you trust are marked normal instead.
            if (s.Kind != "camera" && recent.TryGetValue(s.Key, out var last) && s.Time - last < RepeatOf(s.Kind))
                return;
            recent[s.Key] = s.Time;
            if (recent.Count > 5000)
                foreach (var old in recent.Where(kv => s.Time - kv.Value > RepeatLog).Select(kv => kv.Key).ToList())
                    recent.Remove(old);

            if (!config().IsOff("windows-upgrade")) // off: each signal on its own, as before
                s = Upgrade.Fold(s);
            var learned = s.Learnable && s.Severity < Severity.Red && Learning;
            if (learned)
                store.MarkNormal(s.Key, "learned");
            var id = store.AddSignal(s, learned);
            Print(id, s, learned);
            if (!learned && s.Severity > Severity.Gray)
                Raised?.Invoke(id, s);
        }
    }

    /// <summary>A line in the log. Often written because something failed, so it never fails itself.</summary>
    public void Info(string text)
    {
        try { Write(ConsoleColor.DarkGray, $"{DateTime.Now:HH:mm:ss} {text}"); }
        catch (Exception) { }
    }

    /// <summary>For a check that deletes its folder afterwards.</summary>
    internal void CloseLog() { lock (gate) { log?.Dispose(); log = null; } }

    private void Print(long id, Signal s, bool learned)
    {
        var color = learned ? ConsoleColor.DarkGray : s.Severity switch
        {
            Severity.Red => ConsoleColor.Red,
            Severity.Yellow => ConsoleColor.Yellow,
            _ => ConsoleColor.Gray,
        };
        var tag = learned ? T("НАУЧЕНО") : Signal.SeverityName(s.Severity);
        Write(color, $"{s.Time:HH:mm:ss} #{id} [{tag}] {s.Title}\n" +
                     T($"         Какво се случи:    {s.What}\n") +
                     T($"         Защо е важно:      {s.Why}\n") +
                     T($"         Какво да направиш: {s.Todo}"));
    }

    private void Write(ConsoleColor color, string text)
    {
        text = Pick(text, Lang.Default);
        lock (gate)
        {
            try
            {
                // A new file every day: a guard that runs for months must not write one endless log.
                if (logDay != DateTime.Today)
                {
                    logDay = DateTime.Today;
                    log?.Dispose();
                    log = null;
                    log = new StreamWriter(Paths.LogFile, append: true, new UTF8Encoding(false)) { AutoFlush = true };
                }
                log?.WriteLine(text);
            }
            catch { }
            if (!Environment.UserInteractive)
                return;
            var old = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ForegroundColor = old;
        }
    }
}
