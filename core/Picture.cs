namespace Messiah.Core;

/// <summary>
/// What the living start page draws: the busiest programs with their internet traffic, and the day by hours. The
/// window asks every two seconds while it is open and shown; nothing here is worked out otherwise.
/// </summary>
internal static class Picture
{
    /// <summary>A program as one circle of the picture: all its processes, and its older versions, together.</summary>
    internal sealed class Dot
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        /// <summary>Only when another program here has the same file name.</summary>
        public string? Label { get; set; }
        public string Image { get; set; } = "";
        public string Start { get; set; } = "";
        public string? Ai { get; set; }
        public List<string> Keys { get; } = new();
        public int Pid { get; set; }
        public int Running { get; set; }
        public int Personal { get; set; }
        public int Secrets { get; set; }
        public long Sent { get; set; }
        public long Received { get; set; }
        public long? Blocked { get; set; }
        internal double Busy;
        internal long Weight = -1;
    }

    /// <summary>What a program did with your files, for its panel.</summary>
    internal sealed class Touched
    {
        public int Personal { get; init; }
        public int Secrets { get; init; }
        /// <summary>It reads files for a living (search, antivirus, sync), so they are not counted.</summary>
        public bool Uncounted { get; init; }
        public string? Since { get; init; }
        public List<string> Entered { get; init; } = new();
        public int Guards { get; init; }
        public int Paused { get; init; }
        public List<string> Users { get; init; } = new();
    }

    public static object Now(EtwMonitor etw, Store store, bool full)
    {
        var blocks = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in store.Measures(true))
            if ((string?)m["kind"] == "block" && m["target"] is string target)
                blocks[target] = (long)m["id"]!;
        var all = etw.Dots(blocks);
        return new
        {
            Programs = all.Take(40).Concat(all.Skip(40).Where(d => d.Blocked != null).Take(4)),
            Total = all.Count,
            LastId = store.LastSignalId(),
            Alerts = full ? Alerts(etw, store) : null,
            Waits = full ? Waits(store) : null,
            Hours = full ? Hours(etw, store, DateTime.Now) : null,
        };
    }

    /// <summary>What you have not looked at yet, for one program.</summary>
    internal sealed class Wait
    {
        public long Red { get; set; }
        public long Yellow { get; set; }
        /// <summary>The newest of the strongest.</summary>
        public long Id { get; set; }
        public long Severity { get; set; }
        public string? Title { get; set; }
        public string? Kind { get; set; }
        public string? Ts { get; set; }
    }

    internal static Dictionary<string, Wait> Waits(Store store)
    {
        var waits = new Dictionary<string, Wait>();
        foreach (var r in store.WaitingBy())
        {
            var key = Rules.Stable((string)r["image"]!);
            if (!waits.TryGetValue(key, out var w))
                waits[key] = w = new Wait();
            var (severity, id) = ((long)r["severity"]!, (long)r["id"]!);
            if (severity == 2) w.Red += (long)r["n"]!; else w.Yellow += (long)r["n"]!;
            if ((severity, id).CompareTo((w.Severity, w.Id)) > 0)
                (w.Severity, w.Id, w.Title, w.Kind, w.Ts) = (severity, id, r["title"] as string, r["kind"] as string, r["ts"] as string);
        }
        return waits;
    }

    /// <summary>What still waits for you, the red first; with whether the program itself is still running.</summary>
    private static List<Dictionary<string, object?>> Alerts(EtwMonitor etw, Store store)
    {
        var found = Api.Shown(store.Waiting(3));
        foreach (var s in found)
            s["running"] = s["pid"] is long pid and > 0 && s["image"] is string { Length: > 0 } image &&
                           string.Equals(etw.Find((int)pid)?.Image, image, StringComparison.OrdinalIgnoreCase);
        return found;
    }

    internal static object[] Hours(EtwMonitor etw, Store store, DateTime now)
    {
        var (sent, received) = etw.Traffic.Hours(store);
        var signals = store.SignalHours(now);
        return Enumerable.Range(0, 24).Select(h => (object)new
        {
            Sent = sent[h], Received = received[h],
            Red = signals.GetValueOrDefault((h, 2)), Yellow = signals.GetValueOrDefault((h, 1)),
        }).ToArray();
    }
}
