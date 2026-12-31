namespace Messiah;

/// <summary>What a notification says. In the window, which holds both languages in place; the tests read it too.</summary>
internal static class PopupWords
{
    /// <summary>now: something may be going wrong. later: look when you can. info: usually your own doing.</summary>
    internal static string Level(Popups.Item i) => i.Severity >= 2 ? "now" : i.Kind is "camera" or "windows-upgrade" ? "info" : "later";

    /// <summary>
    /// First how urgent it is, then what happened. Windows cuts the title at 63 characters and the text at 255,
    /// so the title is always one of three short ones and the signal's own title goes into the text.
    /// </summary>
    internal static (string Title, string Text) Words(Popups.Popup p, bool en)
    {
        string T(string bg, string english) => en ? english : bg;
        static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
        var level = Level(p.Top);
        var title = level switch
        {
            "now" => T("Погледни сега", "Look now"),
            "info" => T("Само за сведение", "Just so you know"),
            _ => T("Погледни, когато можеш", "Look when you can"),
        };
        if (level == "now")
        {
            var more = p.Count == 1 ? "" : p.Count == 2 ? T("\nИ още 1 сигнал.", "\nAnd 1 more signal.") : T($"\nИ още {p.Count - 1} сигнала.", $"\nAnd {p.Count - 1} more signals.");
            var head = Cut(p.Top.Title, 120);
            var what = p.Top.What.Split('\n')[0].Trim();
            return (title, head + (what.Length > 0 ? "\n" + Cut(what, 240 - head.Length - more.Length) : "") + more);
        }
        if (p.Count > 1)
            return (title, T($"{p.Count} нови сигнала. Последният: ", $"{p.Count} new signals. The last one: ") + Cut(p.Top.Title, 120) + "\n" + T("Не е спешно.", "Not urgent."));
        return (title, Cut(p.Top.Title, 130) + "\n" + (level == "info"
            ? T("Ако си ти, няма какво да правиш.", "If it is you, there is nothing to do.")
            : T("Не е спешно. Ако си го направил ти, вероятно е наред.", "Not urgent. If you did it yourself, it is probably fine.")));
    }
}
