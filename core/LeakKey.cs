using System.Security.Cryptography;
using System.Text;

namespace Messiah.Core;

/// <summary>
/// "This is normal" on a leak holds for the program and the folders it read, not for the program and everything:
/// a game may read its own folder in Documents and send, but not your other files.
/// The key: leak | program | severity | now or away | folder | folder...
/// </summary>
internal static class LeakKey
{
    private const int Max = 20;

    internal readonly record struct Mark(string Scope, Severity Severity, bool Away);

    /// <summary>
    /// What a mark covers for one file: the folder right under Documents and the like; for a file lying directly in
    /// there, only the files lying directly there ("\*"); for a secret, that very file.
    /// </summary>
    public static string Scope(string path, string? secret)
    {
        if (secret != null)
            return path;
        foreach (var (root, _) in People.PersonalRoots)
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                continue;
            var parts = path[root.Length..].Split('\\');
            if (parts.Length == 1)
                return root + "*";
            // Games share one folder; each has its own inside.
            return root + (parts.Length > 2 && parts[0].Equals("My Games", StringComparison.OrdinalIgnoreCase) ? parts[0] + "\\" + parts[1] : parts[0]);
        }
        return Path.GetDirectoryName(path) + "\\*";
    }

    public static string Build(string program, Severity severity, bool away, IEnumerable<string> scopes)
    {
        var all = scopes.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var shown = all.Take(Max).ToList();
        // Too many to name: the rest is one part that equals only itself, so the mark never covers what it does not name.
        if (all.Count > Max)
            shown.Add("#" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', all).ToLowerInvariant())))[..16]);
        return $"leak|{program}|{severity}|{(away ? "away" : "now")}|{string.Join('|', shown)}";
    }

    /// <summary>The program and what is marked; null for anything else, and for marks from before 2.0.13, which name no folder.</summary>
    public static (string Program, List<Mark> Marks)? Parse(string key)
    {
        var parts = key.Split('|');
        if (parts.Length < 5 || parts[0] != "leak" || parts[3] is not ("now" or "away") || !Enum.TryParse<Severity>(parts[2], out var severity))
            return null;
        return (parts[1], parts.Skip(4).Where(s => s.Length > 0 && s[0] != '#').Select(s => new Mark(s, severity, parts[3] == "away")).ToList());
    }

    /// <summary>A mark on a red signal covers yellow ones too, and one from when nobody was there covers the usual ones; not the other way round.</summary>
    public static bool Covers(IEnumerable<Mark> marks, string scope, Severity severity, bool away) =>
        marks.Any(m => m.Severity >= severity && (m.Away || !away) && m.Scope.Equals(scope, StringComparison.OrdinalIgnoreCase));
}
