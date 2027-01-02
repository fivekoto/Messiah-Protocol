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
        /// <summary>Of the whole processor, in percent, over the last seconds.</summary>
        public double Load { get; set; }
        internal double Busy;
        internal long Weight = -1;
    }

    /// <summary>What a program did with your files, for its panel.</summary>
    internal const int LastFiles = 5, MostFolders = 3;
    internal readonly record struct FolderCount(string Folder, int Files);
    internal readonly record struct LastFile(string File, string Path, string At);

    internal sealed class Touched
    {
        public int Personal { get; init; }
        /// <summary>In which folders they are, the fullest first, and the last ones by name.</summary>
        public List<FolderCount> PersonalFolders { get; init; } = new();
        public int MoreFolders { get; init; }
        public List<LastFile> PersonalLast { get; init; } = new();
        public int Secrets { get; init; }
        /// <summary>What they are: "the cookies of Firefox".</summary>
        public List<string> SecretNames { get; init; } = new();
        /// <summary>It reads files for a living (search, antivirus, sync), so they are not counted.</summary>
        public bool Uncounted { get; init; }
        public string? Since { get; init; }
        public List<string> Entered { get; init; } = new();
        public int Guards { get; init; }
        public int Paused { get; init; }
        public List<string> Users { get; init; } = new();
    }

    public static object Now(EtwMonitor etw, Store store, Jobs jobs, bool full)
    {
        var blocks = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in store.Measures(true))
            if ((string?)m["kind"] == "block" && m["target"] is string target)
                blocks[target] = (long)m["id"]!;
        var all = etw.Dots(blocks);
        foreach (var d in all.Take(40))
            d.Load = etw.Load.NowOf(d.Keys, d.Id == "windows");
        return new
        {
            Programs = all.Take(40).Concat(all.Skip(40).Where(d => d.Blocked != null).Take(4)),
            Total = all.Count,
            LastId = store.LastSignalId(),
            Alerts = full ? Alerts(etw, jobs) : null,
            Waits = full ? Waits(store, all.SelectMany(d => d.Keys), jobs.Waiting().By) : null,
            Day = full ? Day(store, DateTime.Today) : null,
            Hours = full ? Hours(etw, store, DateTime.Now) : null,
        };
    }

    /// <summary>What one program did today that is worth a look; without a program, one kind of signal.</summary>
    internal sealed class DayGroup
    {
        public string Key { get; init; } = "";
        public string Name { get; init; } = "";
        public string? Label { get; set; }
        public string Image { get; init; } = "";
        public string? Kind { get; init; }
        public string? Title { get; init; }
        /// <summary>How many had that same title, and how many other titles there were.</summary>
        public int Same { get; init; }
        public int Others { get; init; }
        public long Severity { get; init; }
        public int Count { get; init; }
        /// <summary>Not looked at yet.</summary>
        public int New { get; init; }
        public long Id { get; init; }
        public string? Ts { get; init; }
    }

    private static string DayKey(Dictionary<string, object?> signal) =>
        signal["image"] is string { Length: > 0 } image ? Rules.Stable(image) : "kind|" + signal["kind"];

    /// <summary>Today by programs: first those with something you have not looked at, the red before the yellow.</summary>
    internal static object Day(Store store, DateTime day)
    {
        var all = store.SignalsOfDay(day);
        var groups = all.Where(r => (long)r["severity"]! > 0).GroupBy(DayKey).Select(g =>
        {
            // The newest of the strongest, and of the unseen before the seen.
            var top = g.OrderBy(r => (long)r["acked"]!).ThenByDescending(r => (long)r["severity"]!).ThenByDescending(r => (long)r["id"]!).First();
            var image = top["image"] as string ?? "";
            return new DayGroup
            {
                Key = g.Key, Image = image, Name = image.Length > 0 ? Path.GetFileName(image) : "", Kind = top["kind"] as string, Title = top["title"] as string,
                Same = g.Count(r => Equals(r["title"], top["title"])), Others = g.Select(r => r["title"]).Distinct().Count() - 1,
                Severity = g.Max(r => (long)r["severity"]!), Count = g.Count(), New = g.Count(r => (long)r["acked"]! == 0),
                Id = g.Max(r => (long)r["id"]!), Ts = g.MaxBy(r => (long)r["id"]!)!["ts"] as string,
            };
        }).OrderBy(d => d.New == 0).ThenByDescending(d => d.Severity).ThenByDescending(d => d.Id).ToList();
        var labels = Labels.Apart(groups.Select(d => d.Image));
        foreach (var d in groups)
            d.Label = labels.GetValueOrDefault(d.Image);
        return new { Groups = groups, NewOnline = all.Where(r => (string?)r["kind"] == "first-net").Select(DayKey).Distinct().Count() };
    }

    internal static List<Dictionary<string, object?>> DayOf(Store store, DateTime day, string key) =>
        store.SignalsOfDay(day).Where(r => (long)r["severity"]! > 0 && DayKey(r) == key).ToList();

    /// <summary>Seen, but only up to the newest one that was shown.</summary>
    internal static int AckDay(Store store, DateTime day, string key, long upTo)
    {
        var ids = DayOf(store, day, key).Where(r => (long)r["acked"]! == 0 && (long)r["id"]! <= upTo).Select(r => (long)r["id"]!).ToList();
        store.AckAll(ids);
        return ids.Count;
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

    /// <summary>The folder of what a start-up entry or service starts, for the program that lives there: a driver or
    /// helper beside CorsairService.exe is that program's. Null for Windows' own and for entries without a file.</summary>
    internal static string? Beside(string? key)
    {
        if (key == null || !(key.StartsWith("autorun|service|") || key.StartsWith("autorun|run|") || key.StartsWith("autorun|task|")))
            return null;
        var file = NoStart.ExeOf(key[(key.LastIndexOf('|') + 1)..]);
        if (file.StartsWith(@"\??\"))
            file = file[4..];
        return !Path.IsPathFullyQualified(file) || Rules.IsWindows(file) ? null : Path.GetDirectoryName(Rules.Stable(file));
    }

    /// <summary>What waits, by program; an entry that names no program goes to one of those in the picture that lives beside it.</summary>
    internal static Dictionary<string, Wait> Waits(Store store, IEnumerable<string>? shown = null, List<Dictionary<string, object?>>? by = null)
    {
        var waits = new Dictionary<string, Wait>();
        var keys = shown?.Order(StringComparer.Ordinal).ToList() ?? new();
        var entries = keys.Count == 0 ? new() : store.WaitingEntries();
        foreach (var r in entries)
            r["owner"] = Beside(r["key"] as string) is { } folder ? keys.FirstOrDefault(k => Path.GetDirectoryName(k) == folder) : null;
        foreach (var r in (by ?? store.WaitingBy()).Concat(entries.Where(e => e["owner"] != null)))
        {
            var key = r.GetValueOrDefault("owner") as string ?? Rules.Stable((string)r["image"]!);
            var n = r.GetValueOrDefault("n") as long? ?? 1;
            if (!waits.TryGetValue(key, out var w))
                waits[key] = w = new Wait();
            var (severity, id) = ((long)r["severity"]!, (long)r["id"]!);
            if (severity == 2) w.Red += n; else w.Yellow += n;
            if ((severity, id).CompareTo((w.Severity, w.Id)) > 0)
                (w.Severity, w.Id, w.Title, w.Kind, w.Ts) = (severity, id, r["title"] as string, r["kind"] as string, r["ts"] as string);
        }
        return waits;
    }

    /// <summary>What still waits for you, the red first; with whether the program itself is still running.</summary>
    private static List<Dictionary<string, object?>> Alerts(EtwMonitor etw, Jobs jobs)
    {
        var found = Api.Shown(jobs.Waiting().Top.Select(r => new Dictionary<string, object?>(r)).ToList());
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
