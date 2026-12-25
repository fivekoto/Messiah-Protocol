namespace Messiah.Core;

/// <summary>
/// A browser's own files that matter to a thief, and what each one really holds. Known programs open them too,
/// mostly to offer "import from your other browser", so the words must tell a key from the passwords themselves.
/// </summary>
internal static class BrowserData
{
    /// <summary>From the least to the most that can be done with it alone.</summary>
    public enum Kind { Key, Forms, Cookies, Passwords }

    private static readonly (string Root, string Owner, string Name)[] Roots =
    {
        (@"\Google\Chrome\User Data\", "chrome.exe", "Chrome"),
        (@"\Microsoft\Edge\User Data\", "msedge.exe", "Edge"),
        (@"\BraveSoftware\Brave-Browser\User Data\", "brave.exe", "Brave"),
        (@"\Vivaldi\User Data\", "vivaldi.exe", "Vivaldi"),
        (@"\Opera Software\", "opera.exe", "Opera"),
        (@"\Mozilla\Firefox\Profiles\", "firefox.exe", "Firefox"),
    };

    // Compared by how the name starts: "Cookies-journal" and "cookies.sqlite-wal" hold the same data.
    private static readonly (string File, Kind Kind)[] Files =
    {
        ("Login Data", Kind.Passwords), ("logins.json", Kind.Passwords),
        ("Cookies", Kind.Cookies),
        ("Web Data", Kind.Forms),
        ("Local State", Kind.Key), ("key4.db", Kind.Key),
    };

    /// <summary>The browser a path belongs to, and what it holds (null for a file that is no secret). Null for no browser.</summary>
    public static (string Browser, string Owner, Kind? Kind)? Of(string path)
    {
        foreach (var (root, owner, name) in Roots)
        {
            if (!path.Contains(root, StringComparison.OrdinalIgnoreCase))
                continue;
            var file = Path.GetFileName(path);
            foreach (var (start, kind) in Files)
                if (file.StartsWith(start, StringComparison.OrdinalIgnoreCase))
                    return (name, owner, kind);
            return (name, owner, null);
        }
        return null;
    }

    public static string Label(string browser, Kind kind) => kind switch
    {
        Kind.Passwords => T($"запазените пароли в {browser}"),
        Kind.Cookies => T($"бисквитките на {browser}"),
        Kind.Forms => T($"данните за попълване на формуляри в {browser}"),
        _ => T($"ключа за данните на {browser}"),
    };

    public static string Why(Kind kind, IReadOnlyCollection<string> browsers) => kind switch
    {
        Kind.Passwords => T("Тук са паролите, запазени в браузъра. Заедно с ключа му те могат да бъдат разчетени."),
        Kind.Cookies => T("Бисквитките пазят влизанията ти в сайтове. С тях някой може да влезе в профилите ти, без да знае паролата."),
        Kind.Forms => T("Тук е това, което браузърът попълва вместо теб: имена, адреси, понякога и банкови карти."),
        _ => T("Това не са самите пароли, а настройките или ключът, с който браузърът ги заключва. Сам ключът не стига, но крадците вземат и него."),
    } + (browsers.Count > 1
        ? T($"\n\nВнимание: програмата е отворила данни на няколко браузъра ({string.Join(", ", browsers)}). Така правят и крадците на пароли.")
        : "");

    /// <summary>Importing is offered as an explanation only for an installed program, never for a script or a fresh download.</summary>
    public static string Todo(Kind kind, bool installed) =>
        (installed ? T("Ако познаваш програмата, най-често така тя предлага да внесе данните ти от друг браузър. Потърси в настройките ѝ „импорт“ и го изключи, ако не ти трябва.\n\n") : "") +
        (kind == Kind.Key
            ? T("Ако не я познаваш, спри я и блокирай ѝ интернета. После виж историята ѝ: ако е отворила и пароли или бисквитки, смени паролите си.")
            : T("Ако не я познаваш, спри я, блокирай ѝ интернета и смени паролите си."));
}
