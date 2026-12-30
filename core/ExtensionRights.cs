using System.Text.Json;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// What a browser extension may do, from its own manifest: its version, its rights as letters, and the day this version
/// came. Short on purpose ("2.15|AC|20261226"), so it is remembered as it is and two versions can be compared.
/// </summary>
internal sealed record ExtensionRights(string Version, string Letters, DateTime Since)
{
    /// <summary>An extension left alone this long and then updated may have changed hands.</summary>
    public const int LongQuietDays = 180;

    public bool AllSites => Letters.Contains('A');

    public override string ToString() => $"{(Version.Length > 30 ? Version[..30] : Version).Replace('|', ' ')}|{Letters}|{Since:yyyyMMdd}";

    public static ExtensionRights? Parse(string text)
    {
        var p = text.Split('|');
        return p.Length == 3 && DateTime.TryParseExact(p[2], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var since) ? new(p[0], p[1], since) : null;
    }

    private static readonly (string Right, char Letter)[] Known =
    {
        ("cookies", 'C'), ("webRequest", 'W'), ("webRequestBlocking", 'W'), ("history", 'H'), ("tabs", 'T'), ("debugger", 'D'),
        ("nativeMessaging", 'N'), ("proxy", 'P'), ("clipboardRead", 'B'), ("management", 'M'),
    };

    public static string LettersOf(IEnumerable<string> rights, IEnumerable<string> sites)
    {
        var all = rights.ToList();
        var letters = all.Concat(sites).Any(EverySite) ? "A" : "";
        foreach (var (right, letter) in Known)
            if (all.Contains(right, StringComparer.OrdinalIgnoreCase) && !letters.Contains(letter))
                letters += letter;
        return letters;
    }

    /// <summary>"&lt;all_urls&gt;", "*://*/*", "https://*/*" and whole endings such as "*://*.com/*".</summary>
    internal static bool EverySite(string pattern) =>
        pattern == "<all_urls>" || Regex.IsMatch(pattern, @"^(\*|https?|http\*)://(\*|\*\.[a-z]{2,6})(:\*)?(/\*?)?$", RegexOptions.IgnoreCase);

    public static ExtensionRights FromManifest(JsonElement root, DateTime since)
    {
        static IEnumerable<string> Texts(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!) : Enumerable.Empty<string>();
        var sites = Texts(root, "host_permissions").ToList();
        if (root.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
            sites.AddRange(scripts.EnumerateArray().SelectMany(s => Texts(s, "matches")));
        var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        return new(version, LettersOf(Texts(root, "permissions"), sites), since);
    }

    /// <summary>In words, the heaviest first. Empty when there is nothing special.</summary>
    public static List<string> Say(string letters)
    {
        var say = new List<string>();
        foreach (var letter in letters)
            if (letter switch
            {
                'A' => T("чете и променя всички сайтове, които отваряш"),
                'C' => T("взима бисквитките, с които си влязъл в сайтовете"),
                'W' => T("вижда какво изпраща и получава браузърът"),
                'H' => T("вижда историята на браузъра"),
                'T' => letters.Contains('A') ? null : T("вижда адресите на отворените страници"),
                'D' => T("управлява страниците като програма за разработчици"),
                'N' => T("говори с програма на компютъра"),
                'P' => T("сменя прокси сървъра"),
                'B' => T("чете копирания текст"),
                'M' => T("управлява другите разширения"),
                _ => null,
            } is { } text)
                say.Add(text);
        return say;
    }
}
