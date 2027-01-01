using System.Globalization;
using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// What an AI may ask Messiah (through MCP, or the button at a signal) to understand one thing: short answers, grouped,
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

    /// <summary>The AI tool that started the program, from the signal's facts.</summary>
    internal static string AiTool(Dictionary<string, object?> signal)
    {
        try
        {
            using var doc = JsonDocument.Parse(signal.GetValueOrDefault("facts") is string { Length: > 0 } f ? f : "{}");
            return doc.RootElement.TryGetProperty("ИИ инструмент", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }
}
