namespace Messiah;

/// <summary>What a notification says: who and what, in as few words as possible. In the window, which holds both
/// languages in place; the tests read it too.</summary>
internal static class PopupWords
{
    /// <summary>The colour. now: something may be going wrong. later: look when you can. info: usually your own doing.</summary>
    internal static string Level(Popups.Item i) => i.Severity >= 2 ? "now" : i.Kind is "camera" or "windows-upgrade" ? "info" : "later";

    // Windows itself starts everything through these: they say nothing about who is behind it.
    private static readonly HashSet<string> Windows = new(StringComparer.OrdinalIgnoreCase)
        { "explorer.exe", "svchost.exe", "sihost.exe", "services.exe", "wininit.exe", "winlogon.exe", "userinit.exe" };

    /// <summary>Title: the signal's own, it names the program. Line: what it did. By: through which program. More: how many others.</summary>
    internal static (string Title, string Line, string By, string More) Words(Popups.Popup p, bool en)
    {
        string T(string bg, string english) => en ? english : bg;
        static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

        // "a.exe → b.exe → c.exe opened D:\x": the line is "opened D:\x", and a.exe is who is behind it.
        var line = p.Top.What.Split('\n')[0].Trim();
        var by = "";
        var steps = line.Split(" → ");
        if (steps.Length > 1)
        {
            line = steps[^1];
            by = steps[..^1].FirstOrDefault(s => !Windows.Contains(s)) ?? "";
        }
        // The title has named the program already: neither its name nor its whole path again.
        var process = p.Top.Process;
        var named = process.Length == 0 ? -1 : line.IndexOf(process + " ", StringComparison.OrdinalIgnoreCase);
        if (named == 0 || named > 0 && line[named - 1] == '\\' && (line[0] == '<' || line.Length > 2 && line[1] == ':'))
            line = line[(named + process.Length + 1)..];
        foreach (var also in new[] { "и програмите, пуснати от него, ", "and the programs it started " })
            if (line.StartsWith(also, StringComparison.Ordinal))
                line = line[also.Length..];
        if (line.Length > 0)
            line = char.ToUpper(line[0]) + line[1..];
        if (by.Equals(process, StringComparison.OrdinalIgnoreCase) || by.Length > 40)
            by = "";
        return (Cut(p.Top.Title, 120), Cut(line, 160), by.Length > 0 ? T("пуснат от ", "started by ") + by : "",
            p.Count > 1 ? T($"и още {p.Count - 1}", $"and {p.Count - 1} more") : "");
    }
}
