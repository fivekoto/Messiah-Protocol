namespace Messiah.Core;

/// <summary>
/// What pops up on the screen. Only that: a signal that does not pop up is still raised and kept, unlike one of a rule
/// that is turned off. It goes by the colour of the signal itself, for one rule can raise both yellow and red ones.
/// </summary>
internal static class Notify
{
    /// <summary>red: only red ones. balanced: red at once, yellow together, at most once an hour. all: each at once.</summary>
    public static readonly string[] Modes = { "red", "balanced", "all" };

    /// <summary>Always pops up: otherwise Messiah could be stopped without you hearing of it.</summary>
    public static bool Locked(string kind) => kind == "messiah-stopped";

    public static string Mode(Config c) => Modes.Contains(c.Notify) ? c.Notify : "balanced";

    /// <summary>For one rule: template, always or never.</summary>
    public static string Choice(Config c, string kind) =>
        Locked(kind) ? "always" : c.NotifyRules.GetValueOrDefault(kind) is "always" or "never" ? c.NotifyRules[kind] : "template";

    /// <summary>now, later (together with others) or no.</summary>
    public static string When(Config c, string kind, long severity) => When(c, Mode(c), kind, severity);

    public static string When(Config c, string mode, string kind, long severity) =>
        severity <= (long)Severity.Gray ? "no" : Choice(c, kind) switch
        {
            "always" => "now",
            "never" => "no",
            _ => severity >= (long)Severity.Red || mode == "all" ? "now" : mode == "balanced" ? "later" : "no",
        };

    /// <summary>After this change something would pop up later than now, or not at all: Windows asks you first.</summary>
    public static bool Weaker(Config c, string op, string value, string kind)
    {
        static int Rank(string when) => when switch { "now" => 2, "later" => 1, _ => 0 };
        var next = new Config { Notify = c.Notify, NotifyRules = new(c.NotifyRules) };
        Change(next, op, value, kind);
        return Catalog.All.Any(r => new[] { Severity.Yellow, Severity.Red }.Any(s => Rank(When(next, r.Kind, (long)s)) < Rank(When(c, r.Kind, (long)s))));
    }

    public static void Change(Config c, string op, string value, string kind)
    {
        if (op == "setNotify")
            c.Notify = value;
        else if (value == "template")
            c.NotifyRules.Remove(kind);
        else
            c.NotifyRules[kind] = value;
    }

    /// <summary>About how many would have popped up in these signals, with each template.</summary>
    public static Dictionary<string, int> Count(Config c, IEnumerable<(DateTime Time, string Kind, long Severity)> signals)
    {
        var list = signals.ToList();
        return Modes.ToDictionary(m => m, m =>
            list.Count(s => When(c, m, s.Kind, s.Severity) == "now") +
            list.Where(s => When(c, m, s.Kind, s.Severity) == "later").Select(s => s.Time.Ticks / TimeSpan.TicksPerHour).Distinct().Count());
    }
}
