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
            Hours = full ? Hours(etw, store, DateTime.Now) : null,
        };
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
