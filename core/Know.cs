using System.Globalization;
using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// What the model on your computer may ask Messiah to understand one thing: short answers, grouped,
/// with numbers of signals to ask further about. Only reading; nothing here changes anything or looks inside files.
/// </summary>
internal static class Know
{
    public static object Overview(Store store, Config config, int hours)
    {
        var report = Report.Build(store, hours);
        var groups = (List<Dictionary<string, object?>>)report["groups"]!;
        return new
        {
            From = report["from"], To = report["to"], Signals = report["total"], Red = report["red"], Yellow = report["yellow"], LongestQuiet = report["quiet"],
            RulesTurnedOff = config.RulesOff.Where(k => Catalog.Find(k) != null),
            Groups = groups.Take(30).Select(g => new { Id = g["id"], Level = g["level"], Verdict = g["verdict"], Kind = g["kind"], Severity = g["severity"], Title = g["title"], Count = g["count"], First = g["first"], Last = g["last"], AiTool = g["ai"] }),
            MoreGroups = Math.Max(0, groups.Count - 30),
        };
    }

    /// <summary>A moment as a person or a model writes it: 14:30 (today), 2027-01-01, 2027-01-01T14:30.</summary>
    public static DateTime Moment(string text)
    {
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at))
            throw new ArgumentException(T("Времето се пише така: 14:30 (днес) или 2027-01-31T14:30."));
        return at;
    }

    public static object Period(Store store, DateTime from, DateTime to, int min = 0, long except = 0)
    {
        if (to <= from)
            throw new ArgumentException(T("Краят трябва да е след началото."));
        if (to - from > TimeSpan.FromDays(7))
            throw new ArgumentException(T("Най-много 7 дни наведнъж."));
        var signals = store.SignalsBetween(from, to).Where(s => (long)s["severity"]! >= min && (long)s["id"]! != except).ToList();
        var groups = signals.GroupBy(s => (s["process"], s["title"])).Select(g => new
        {
            Id = g.Last()["id"], First = g.First()["ts"], Last = g.Last()["ts"], Kind = g.Last()["kind"], Severity = g.Max(s => (long)s["severity"]!), Title = g.Key.Item2,
            Program = g.Key.Item1, Count = g.Count(), AiTool = AiTool(g.Last()), Usual = g.All(s => (long)s["learned"]! == 1),
        }).ToList();
        var ended = store.StoriesBetween(from, to);
        return new
        {
            From = from.ToString("O"), To = to.ToString("O"), Signals = groups.OrderByDescending(g => g.Severity).ThenBy(g => g.First).Take(40).OrderBy(g => g.First), MoreSignals = Math.Max(0, groups.Count - 40),
            ProgramsThatEnded = ended.Take(30).Select(p => new { p.Image, p.Times, p.Last }), MorePrograms = Math.Max(0, ended.Count - 30),
        };
    }

    /// <summary>What a person would look at next to a signal: the minutes around it, how often this happens, and the program's usual traffic.</summary>
    public static object Around(Store store, Dictionary<string, object?> signal)
    {
        var at = DateTime.Parse((string)signal["ts"]!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var week = DateTime.Today.AddDays(-6);
        var key = signal["image"] is string { Length: > 0 } image ? Rules.Stable(image) : null;
        return new
        {
            SameKindFromThisProgramIn30Days = store.CountLike(signal["kind"] as string ?? "", signal["process"] as string ?? "", DateTime.Now.AddDays(-30)),
            TenMinutesAround = Period(store, at.AddMinutes(-10), at.AddMinutes(10), 0, (long)signal["id"]!),
            TrafficOfTheProgramByDay = key == null ? null : store.TrafficDays(week, false, key),
            TalksToThisWeek = key == null ? null : Owners(store, week, new[] { key }).Take(8),
        };
    }

    public static object Find(Store store, string q)
    {
        q = q.Trim();
        if (q.Length < 2)
            throw new ArgumentException(T("Напиши поне 2 знака."));
        var found = store.Search(q);
        List<Dictionary<string, object?>> Rows(string k) => (List<Dictionary<string, object?>>)found[k]!;
        var signals = Rows("signals").GroupBy(s => (s["process"], s["title"])).ToList();
        return new
        {
            Query = q,
            Signals = signals.Take(30).Select(g => new { Id = g.First()["id"], Last = g.First()["ts"], First = g.Last()["ts"], Kind = g.First()["kind"], Severity = g.Max(s => (long)s["severity"]!), Title = g.Key.Item2, Count = g.Count(), MarkedNormal = g.First()["normal"] }),
            MoreSignals = Math.Max(0, signals.Count - 30),
            Programs = Rows("programs"),
            RanBefore = Rows("stories").GroupBy(s => s["image"]).Take(15).Select(g => new { Image = g.Key, Times = g.Count(), Last = g.First()["ts"] }),
            Measures = Rows("measures"),
            MarkedNormal = Rows("normal").Select(n => new { Title = n["title"], Since = n["since"] }),
        };
    }

    public static object Traffic(Store store, string? program, int days)
    {
        days = Math.Clamp(days, 1, 366);
        var from = DateTime.Today.AddDays(1 - days);
        var all = store.TrafficPrograms(from);
        if (string.IsNullOrWhiteSpace(program))
            return new { From = from.ToString("yyyy-MM-dd"), Programs = all.Take(30), MorePrograms = Math.Max(0, all.Count - 30), Days = store.TrafficDays(from, days > 62, null) };
        var one = all.Where(p => ((string)p["program"]!).Contains(Rules.Stable(program), StringComparison.OrdinalIgnoreCase) || (p["image"] as string ?? "").Contains(program, StringComparison.OrdinalIgnoreCase)).Take(10).ToList();
        var keys = one.Select(p => (string)p["program"]!).ToList();
        var talks = DateTime.Today.AddDays(1 - Math.Min(days, 31));
        return new
        {
            From = from.ToString("yyyy-MM-dd"), Programs = one,
            Days = keys.Count == 1 ? store.TrafficDays(from, days > 62, keys[0]) : null,
            TalksToSince = talks.ToString("yyyy-MM-dd"), TalksTo = keys.Count == 0 ? null : Owners(store, talks, keys).Take(25),
        };
    }

    private static IEnumerable<object> Owners(Store store, DateTime from, IReadOnlyCollection<string> keys) =>
        store.Talks(from, keys.ToList()).GroupBy(r => (r.Owner, r.Country)).Select(g => new { g.Key.Owner, g.Key.Country, Sent = g.Sum(r => r.Sent), Received = g.Sum(r => r.Received), Tracking = g.Any(r => r.Tracker.Length > 0) })
            .OrderByDescending(o => o.Sent + o.Received);

    public static object Folders(Store store, Config config, int days) => new
    {
        Folders = config.Guards.Select(g => new { g.Path, g.Locked, g.Paused, StopsPrograms = g.Kill, Allowed = g.Allow }),
        Visits = GuardVisits.View(store, days),
        Signals = store.SignalsBetween(DateTime.Today.AddDays(1 - Math.Clamp(days, 1, 31)), DateTime.Now).Where(s => s["kind"] is "guard" or "bait").TakeLast(30)
            .Select(s => new { Id = s["id"], Ts = s["ts"], Severity = s["severity"], Title = s["title"], Program = s["process"] }),
    };

    /// <summary>
    /// The facts for a question in your own words: first what the question names, then the period as a whole.
    /// Short, with sizes and times a person would write, so that a small model at home can use them too.
    /// </summary>
    public static object Ask(Store store, Config config, string question, int hours, Load? load = null)
    {
        hours = Math.Clamp(hours, 1, 24 * 31);
        DateTime to = DateTime.Now, from = to.AddHours(-hours);
        var days = hours <= 24 ? 1 : (hours + 23) / 24;
        var since = DateTime.Today.AddDays(1 - days);
        var traffic = store.TrafficPrograms(since);
        static string File(Dictionary<string, object?> p) => Path.GetFileName((p["image"] as string is { Length: > 0 } i ? i : (string)p["program"]!));
        object Row(Dictionary<string, object?> p) => new { Program = File(p), Sent = Size((long)p["sent"]!), Received = Size((long)p["received"]!) };

        // Names are written in Latin letters, whatever the language of the question.
        var named = System.Text.RegularExpressions.Regex.Matches(question, @"[A-Za-z0-9][A-Za-z0-9_.\-]{2,}").Select(m => m.Value.TrimEnd('.', '-')).Where(w => w.Any(char.IsAsciiLetter) && !Common.Contains(w))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).Select(word =>
            {
                var programs = traffic.Where(p => File(p).Contains(word, StringComparison.OrdinalIgnoreCase)).Take(4).ToList();
                var keys = programs.Select(p => (string)p["program"]!).ToList();
                var found = ((List<Dictionary<string, object?>>)store.Search(word)["signals"]!).Where(s => At(s["ts"]) >= from).ToList();
                return new
                {
                    Word = word, Traffic = programs.Select(Row),
                    TalksTo = keys.Count == 0 ? null : store.Talks(since, keys).GroupBy(r => (r.Owner, r.Country)).Select(g => (g.Key, Sent: g.Sum(r => r.Sent), Received: g.Sum(r => r.Received))).OrderByDescending(o => o.Sent + o.Received).Take(8)
                        .Select(o => new { o.Key.Owner, o.Key.Country, Sent = Size(o.Sent), Received = Size(o.Received) }),
                    Signals = Groups(found, 10),
                };
            }).Where(w => w.Traffic.Any() || w.Signals.Any()).ToList();

        var signals = store.SignalsBetween(from, to);
        return new
        {
            From = Short(from), To = Short(to), NamedInTheQuestion = named,
            Red = signals.Count(s => (long)s["severity"]! == 2), Yellow = signals.Count(s => (long)s["severity"]! == 1), Grey = signals.Count(s => (long)s["severity"]! == 0),
            Signals = Groups(signals.Where(s => (long)s["severity"]! > 0), 15),
            SentMost = traffic.OrderByDescending(p => (long)p["sent"]!).Take(8).Select(Row),
            ReceivedMost = traffic.OrderByDescending(p => (long)p["received"]!).Take(5).Select(Row),
            Processor = load?.Facts(store, days),
            GuardedFolders = config.Guards.Select(g => new { g.Path, g.Locked, g.Paused }),
            RulesTurnedOff = config.RulesOff.Where(k => Catalog.Find(k) != null),
        };
    }

    private static readonly HashSet<string> Common = new("what who how why when where the and was did does are has have any most today yesterday week last days program programs file files data sent send internet computer messiah".Split(' '), StringComparer.OrdinalIgnoreCase);

    private static DateTime At(object? ts) => DateTime.Parse((string)ts!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    private static string Short(DateTime at) => at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static List<object> Groups(IEnumerable<Dictionary<string, object?>> signals, int most) => signals.GroupBy(s => (s["process"], s["title"]))
        .Select(g => (Severity: g.Max(s => (long)s["severity"]!), Last: g.Max(s => At(s["ts"])), Count: g.Count(), g.Key.Item2, Tool: AiTool(g.Last()), Id: g.Last()["id"]))
        .OrderByDescending(g => g.Severity).ThenByDescending(g => g.Last).Take(most)
        .Select(g => (object)new { g.Id, Colour = g.Severity == 2 ? "red" : g.Severity == 1 ? "yellow" : "grey", Title = g.Item2, Times = g.Count, Last = Short(g.Last), StartedByAiTool = g.Tool.Length > 0 ? g.Tool : null }).ToList();

    internal static string Size(long bytes) => bytes < 1000 ? bytes + " B" : bytes < 1_000_000 ? (bytes / 1e3).ToString("0", CultureInfo.InvariantCulture) + " KB"
        : bytes < 1_000_000_000 ? (bytes / 1e6).ToString("0.#", CultureInfo.InvariantCulture) + " MB" : (bytes / 1e9).ToString("0.##", CultureInfo.InvariantCulture) + " GB";

    /// <summary>The AI tool that started the program, from the signal's facts.</summary>
    internal static string AiTool(Dictionary<string, object?> signal) => Fact(signal, "ИИ инструмент");

    internal static string Fact(Dictionary<string, object?> signal, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(signal.GetValueOrDefault("facts") is string { Length: > 0 } f ? f : "{}");
            return doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }
}
