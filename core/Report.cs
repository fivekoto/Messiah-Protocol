using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// What happened over a period (the night, a day, a week): the signals grouped by program and kind, each group
/// sorted into important, worth a look, or noise, with one line on why. The same reading a person would do
/// by going through the log, so the morning starts with three lines instead of a hundred.
/// </summary>
internal static class Report
{
    public static Dictionary<string, object?> Build(Store store, int hours)
    {
        hours = Math.Clamp(hours, 1, 24 * 14);
        var to = DateTime.Now;
        var from = to.AddHours(-hours);
        var rows = store.SignalsSince(from);

        var groups = rows
            // By title too: the start-with-Windows signals have no program, and one red entry must not
            // lend its title to seventy quiet ones.
            .GroupBy(r => (Kind: Str(r, "kind"), Process: Str(r, "process"), Title: Str(r, "title")))
            .Select(g => Group(g.Key.Kind, g.Key.Process, g.ToList()))
            .OrderBy(g => Rank((string)g["level"]!))
            .ThenByDescending(g => (long)g["severity"]!)
            .ThenByDescending(g => (int)g["count"]!)
            .ToList();

        // The longest stretch with no signal at all: "nothing happened between 03:00 and 07:00" is news too.
        var times = rows.Select(r => DateTime.Parse(Str(r, "ts"))).Append(from).Append(to).OrderBy(x => x).ToList();
        var quiet = times.Zip(times.Skip(1), (a, b) => (From: a, To: b)).MaxBy(x => x.To - x.From);

        return new()
        {
            ["from"] = from.ToString("O"),
            ["to"] = to.ToString("O"),
            ["hours"] = hours,
            ["total"] = rows.Count,
            ["red"] = rows.Count(r => Sev(r) == 2 && !Learned(r)),
            ["yellow"] = rows.Count(r => Sev(r) == 1 && !Learned(r)),
            ["quiet"] = rows.Count == 0 || quiet.To - quiet.From < TimeSpan.FromHours(1) ? null
                : new Dictionary<string, object?> { ["from"] = quiet.From.ToString("O"), ["to"] = quiet.To.ToString("O") },
            ["groups"] = groups,
        };
    }

    private static Dictionary<string, object?> Group(string kind, string process, List<Dictionary<string, object?>> rows)
    {
        var top = rows.OrderByDescending(Sev).ThenByDescending(r => (long)r["id"]!).First();
        var severity = Sev(top);
        var allQuiet = rows.All(r => Learned(r) || Sev(r) == 0);
        var ai = rows.Select(AiTool).FirstOrDefault(a => a.Length > 0) ?? "";
        var away = rows.Any(r => Str(r, "title").Contains("докато те нямаше"));
        var (level, verdict) =
            allQuiet ? ("noise", T("Записано тихо: обичайна работа на компютъра."))
            : kind == "scan" ? ("important", T("Програма, достъпна от интернет, е проверявана отвън за пароли и ключове."))
            : kind == "camera" ? ("check", T("Камера или микрофон. Ако не си ги ползвал ти по това време, провери."))
            : severity == 2 && away && ai.Length == 0 ? ("important", T("Случи се, докато не беше на компютъра."))
            : severity == 2 && ai.Length > 0 ? ("check", T($"Работа на ИИ инструмента {ai}: вероятно задача, която си му дал."))
            : severity == 2 ? ("important", T("Червен сигнал: виж дали ти си го направил."))
            : ("check", T("Ново или необичайно: виж дали го познаваш."));
        return new()
        {
            ["level"] = level,
            ["verdict"] = verdict,
            ["kind"] = kind,
            ["process"] = process,
            ["image"] = Str(top, "image"),
            ["count"] = rows.Count,
            ["severity"] = severity,
            ["acked"] = rows.All(r => r["acked"] is long a && a == 1),
            ["first"] = rows.Min(r => Str(r, "ts")),
            ["last"] = rows.Max(r => Str(r, "ts")),
            ["id"] = top["id"],
            ["title"] = Str(top, "title"),
            ["what"] = Rules.Cut(Str(top, "what"), 400),
            ["ai"] = ai,
            ["ids"] = rows.Select(r => r["id"]).Take(30).ToList(),
        };
    }

    private static int Rank(string level) => level switch { "important" => 0, "check" => 1, _ => 2 };
    private static string Str(Dictionary<string, object?> r, string k) => r.GetValueOrDefault(k) as string ?? "";
    private static long Sev(Dictionary<string, object?> r) => r["severity"] is long s ? s : 0;
    private static bool Learned(Dictionary<string, object?> r) => r["learned"] is long l && l == 1;

    /// <summary>The AI tool that started the program, from the signal's facts.</summary>
    private static string AiTool(Dictionary<string, object?> r)
    {
        try
        {
            using var doc = JsonDocument.Parse(Str(r, "facts") is { Length: > 0 } f ? f : "{}");
            return doc.RootElement.TryGetProperty("ИИ инструмент", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }
}
