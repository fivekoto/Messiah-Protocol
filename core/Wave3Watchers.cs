using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Win32;

namespace Messiah.Core;

// --- Trusted root certificates -------------------------------------------------------------------------------

/// <summary>
/// Certificates added to the trusted roots, for the machine and for each person. Such a certificate lets its owner
/// read and change HTTPS traffic. Read from the registry, without the store that Windows fills on its own with
/// the roots it updates (that store is not watched, so Windows' own updates do not raise anything).
/// </summary>
internal sealed class RootCertWatcher : Watcher
{
    public RootCertWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "root-cert";
    private readonly HashSet<string> unread = new();
    protected override bool OutOfSight(string key) => unread.Contains(key[..key.IndexOf('|')]);

    private static readonly string[] MachineKeys =
    {
        @"SOFTWARE\Microsoft\SystemCertificates\ROOT\Certificates",
        @"SOFTWARE\Policies\Microsoft\SystemCertificates\Root\Certificates",
        @"SOFTWARE\Microsoft\EnterpriseCertificates\Root\Certificates",
    };
    private static readonly string[] UserKeys =
    {
        @"Software\Microsoft\SystemCertificates\Root\Certificates",
        @"Software\Policies\Microsoft\SystemCertificates\Root\Certificates",
    };

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        foreach (var path in MachineKeys)
            using (var key = Registry.LocalMachine.OpenSubKey(path))
                Read(key, "компютъра", look);
        unread.Clear();
        foreach (var person in People.Profiles)
        {
            if (person.Hive == null)
                unread.Add(Path.GetFileName(person.Home));
            foreach (var path in UserKeys)
                using (var key = person.Hive?.OpenSubKey(path))
                    Read(key, Path.GetFileName(person.Home), look);
        }
        return look;
    }

    private static void Read(RegistryKey? key, string whose, Dictionary<string, string> look)
    {
        if (key == null)
            return;
        foreach (var thumb in key.GetSubKeyNames())
        {
            using var cert = key.OpenSubKey(thumb);
            var name = cert?.GetValue("Blob") is byte[] blob ? SubjectOf(blob) : null;
            look[$"{whose}|{thumb.ToUpperInvariant()}"] = name ?? thumb;
        }
    }

    /// <summary>The stored blob is a list of properties (id, reserved, length, data); property 32 is the certificate.</summary>
    private static string? SubjectOf(byte[] blob)
    {
        for (var at = 0; at + 12 <= blob.Length;)
        {
            var id = BitConverter.ToInt32(blob, at);
            var length = BitConverter.ToInt32(blob, at + 8);
            if (length < 0 || at + 12 + length > blob.Length)
                return null;
            if (id == 32)
            {
                try
                {
                    using var c = X509CertificateLoader.LoadCertificate(blob.AsSpan(at + 12, length));
                    var simple = c.GetNameInfo(X509NameType.SimpleName, false);
                    return $"{(string.IsNullOrEmpty(simple) ? c.Subject : simple)} (до {c.NotAfter:dd.MM.yyyy})";
                }
                catch { return null; }
            }
            at += 12 + length;
        }
        return null;
    }

    protected override void Added(string key, string value)
    {
        var whose = key[..key.IndexOf('|')];
        Bus.Raise(new Signal
        {
            Kind = "root-cert", Severity = Severity.Red,
            Title = T($"Нов доверен коренен сертификат: {value}"),
            What = T($"В доверените коренни сертификати {(whose == "компютъра" ? T("на компютъра") : T($"на {whose}"))} е добавен „{value}“ (отпечатък {key[(key.IndexOf('|') + 1)..]})."),
            Why = T("Който държи такъв сертификат, може да чете и променя връзките ти по HTTPS: пароли, поща, банка. Така работят и някои вредни програми, и програми за подслушване."),
            Todo = T("Ако не си инсталирал нещо, което го изисква (служебна мрежа, родителски контрол, антивирус, който преглежда HTTPS, инструмент за разработка), премахни го: certmgr.msc → Доверени коренни сертифициращи органи."),
            Key = "root-cert|" + key.ToLowerInvariant(),
        });
    }
}

// --- Browser extensions --------------------------------------------------------------------------------------

/// <summary>Extensions added to a browser of any person on this computer. A look every minute is enough.</summary>
internal sealed class ExtensionWatcher : Watcher
{
    public ExtensionWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "extensions";

    private static readonly (string Browser, string Folder)[] Chromium =
    {
        ("Chrome", @"AppData\Local\Google\Chrome\User Data"),
        ("Edge", @"AppData\Local\Microsoft\Edge\User Data"),
        ("Brave", @"AppData\Local\BraveSoftware\Brave-Browser\User Data"),
        ("Vivaldi", @"AppData\Local\Vivaldi\User Data"),
        ("Opera", @"AppData\Roaming\Opera Software\Opera Stable"),
        ("Chromium", @"AppData\Local\Chromium\User Data"),
    };

    /// <summary>In front of the key of an extension: what it may do (ExtensionRights). Without it: its name.</summary>
    public const string May = "may|";

    private Dictionary<string, string>? cached;
    private DateTime cachedAt;
    // A version's folder does not change once it is there, so each is read once.
    private Dictionary<string, (string? Name, ExtensionRights Rights)> read = new();
    private readonly HashSet<string> unread = new();
    internal TimeSpan KeepFor = TimeSpan.FromMinutes(1);
    internal Func<IEnumerable<string>> Homes = () => People.Profiles.Select(p => p.Home);

    protected override bool OutOfSight(string key) => unread.Contains(key);

    protected override Dictionary<string, string> Look()
    {
        if (cached != null && DateTime.Now - cachedAt < KeepFor)
            return cached;
        var look = new Dictionary<string, string>();
        var still = new Dictionary<string, (string?, ExtensionRights)>();
        unread.Clear();
        foreach (var home in Homes())
        {
            var who = Path.GetFileName(home);
            foreach (var (browser, folder) in Chromium)
            {
                var root = Path.Combine(home, folder);
                if (!Directory.Exists(root))
                    continue;
                // Opera keeps one profile in the folder itself; the others have Default and "Profile N".
                var profiles = Directory.Exists(Path.Combine(root, "Extensions")) ? new[] { root }
                    : Directory.EnumerateDirectories(root).Where(d => Directory.Exists(Path.Combine(d, "Extensions"))).ToArray();
                foreach (var profile in profiles)
                    foreach (var ext in SafeDirs(Path.Combine(profile, "Extensions")))
                    {
                        var id = Path.GetFileName(ext);
                        if (id == "Temp" || SafeDirs(ext).OrderByDescending(VersionOf).ThenByDescending(d => d).FirstOrDefault() is not { } version)
                            continue;
                        var key = $"{browser}|{who}|{Path.GetFileName(profile)}|{id}";
                        if (!read.TryGetValue(version, out var known))
                        {
                            if (Manifest(version) is not { } fresh)
                            {
                                // Being written this very moment, or damaged: nothing is concluded.
                                unread.Add(key);
                                unread.Add(May + key);
                                continue;
                            }
                            known = fresh;
                        }
                        still[version] = known;
                        look[key] = known.Name ?? id;
                        look[May + key] = known.Rights.ToString();
                    }
            }
            foreach (var profile in SafeDirs(Path.Combine(home, @"AppData\Roaming\Mozilla\Firefox\Profiles")))
                foreach (var (id, name, rights) in FirefoxAddons(Path.Combine(profile, "extensions.json")))
                {
                    var key = $"Firefox|{who}|{Path.GetFileName(profile)}|{id}";
                    look[key] = name;
                    look[May + key] = rights.ToString();
                }
        }
        read = still;
        cached = look;
        cachedAt = DateTime.Now;
        return look;
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToList() : Enumerable.Empty<string>(); }
        catch { return Enumerable.Empty<string>(); }
    }

    /// <summary>"1.10.2_0" comes after "1.9_0".</summary>
    private static Version VersionOf(string folder)
    {
        var name = Path.GetFileName(folder).Split('_')[0];
        return Version.TryParse(name.Contains('.') ? name : name + ".0", out var v) ? v : new Version(0, 0);
    }

    private static (string? Name, ExtensionRights Rights)? Manifest(string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            return (ChromiumName(folder), ExtensionRights.FromManifest(doc.RootElement, Directory.GetCreationTime(folder)));
        }
        catch { return null; }
    }

    /// <summary>The name in manifest.json; "__MSG_x__" names come from the extension's own translations.</summary>
    private static string? ChromiumName(string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (name is not { } msg || !msg.StartsWith("__MSG_") || !msg.EndsWith("__"))
                return name;
            var wanted = msg[6..^2];
            var locale = doc.RootElement.TryGetProperty("default_locale", out var l) ? l.GetString() : "en";
            foreach (var lang in new[] { locale, "en", "en_US" }.Distinct())
            {
                var file = Path.Combine(folder, "_locales", lang ?? "en", "messages.json");
                if (!File.Exists(file))
                    continue;
                using var messages = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var p in messages.RootElement.EnumerateObject())
                    if (p.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) && p.Value.TryGetProperty("message", out var m))
                        return m.GetString();
            }
            return null;
        }
        catch { return null; }
    }

    /// <summary>Extensions the person added (not the ones that come with the browser).</summary>
    private static IEnumerable<(string Id, string Name, ExtensionRights Rights)> FirefoxAddons(string file)
    {
        var found = new List<(string, string, ExtensionRights)>();
        try
        {
            if (!File.Exists(file))
                return found;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var a in doc.RootElement.GetProperty("addons").EnumerateArray())
            {
                string? S(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (S(a, "type") != "extension" || S(a, "location") != "app-profile" || S(a, "id") is not { } id)
                    continue;
                // The browser's own parts (signed by its maker, so no one else can take these ids).
                if (id.EndsWith("@mozilla.org", StringComparison.OrdinalIgnoreCase) || id.EndsWith("@mozilla.com", StringComparison.OrdinalIgnoreCase))
                    continue;
                var name = a.TryGetProperty("defaultLocale", out var dl) ? S(dl, "name") : null;
                var sites = new List<string>();
                var rights = new List<string>();
                if (a.TryGetProperty("userPermissions", out var up) && up.ValueKind == JsonValueKind.Object)
                    foreach (var (list, into) in new[] { ("origins", sites), ("permissions", rights) })
                        if (up.TryGetProperty(list, out var each) && each.ValueKind == JsonValueKind.Array)
                            into.AddRange(each.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
                var since = a.TryGetProperty("updateDate", out var u) && u.ValueKind == JsonValueKind.Number && u.TryGetInt64(out var ms)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : DateTime.Today;
                found.Add((id, name ?? id, new(S(a, "version") ?? "", ExtensionRights.LettersOf(rights, sites), since)));
            }
        }
        catch { }
        return found;
    }

    protected override void Changed(string key, string before, string after)
    {
        if (!key.StartsWith(May, StringComparison.Ordinal) || ExtensionRights.Parse(before) is not { } old || ExtensionRights.Parse(after) is not { } now)
            return;
        var of = key[May.Length..];
        if (Updated(of, cached?.GetValueOrDefault(of) ?? of.Split('|')[^1], old, now) is { } signal)
            Bus.Raise(signal);
    }

    /// <summary>Yellow when it gained rights, or came back to life after a long time; gray for an ordinary update of one that sees every site.</summary>
    internal static Signal? Updated(string key, string name, ExtensionRights old, ExtensionRights now)
    {
        var p = key.Split('|');
        var gained = ExtensionRights.Say(new string(now.Letters.Where(c => !old.Letters.Contains(c)).ToArray()));
        var quiet = (int)(now.Since - old.Since).TotalDays;
        var awake = now.AllSites && quiet >= ExtensionRights.LongQuietDays;
        if (gained.Count == 0 && (old.Version == now.Version || !now.AllSites))
            return null;
        return new Signal
        {
            Kind = "extension", Severity = gained.Count > 0 || awake ? Severity.Yellow : Severity.Gray,
            Title = gained.Count > 0 ? T($"Разширение в {p[0]} получи повече права: {name}")
                : awake ? T($"Разширение в {p[0]} се обнови след дълго време: {name}") : T($"Обновено разширение в {p[0]}: {name}"),
            What = T($"Разширението „{name}“ ({p[3]}) в {p[0]} на {p[1]} се обнови от версия {old.Version} на {now.Version}.") +
                (gained.Count > 0 ? T(" Вече може и това:") + List(gained) : T(" Може да прави това:") + List(ExtensionRights.Say(now.Letters))) +
                (awake ? "\n\n" + T($"Предишната му версия беше отпреди {quiet} дни.") : ""),
            Why = awake || gained.Count > 0 ? T("Разширенията се обновяват сами. Понякога старо и познато разширение се продава и новият собственик добавя следене или реклами.")
                : T("Разширенията се обновяват сами, без да питат. Това вижда всичко, което отваряш, затова Messiah го записва."),
            Todo = awake || gained.Count > 0 ? T("Ако вече не го ползваш или не му вярваш, махни го от страницата с разширения на браузъра.") : T("Нищо, ако го ползваш и му вярваш."),
            Key = $"extension|updated|{p[3].ToLowerInvariant()}|{now.Version}|{now.Letters}",
        };
    }

    private static string List(IEnumerable<string> what) => string.Concat(what.Select(w => "\n• " + w));

    protected override void Added(string key, string value)
    {
        if (key.StartsWith(May, StringComparison.Ordinal))
            return;
        var p = key.Split('|');
        var may = cached?.GetValueOrDefault(May + key) is { } text && ExtensionRights.Parse(text) is { } rights ? ExtensionRights.Say(rights.Letters) : new();
        Bus.Raise(new Signal
        {
            Kind = "extension", Severity = Severity.Yellow, Learnable = true,
            Title = T($"Ново разширение в {p[0]}: {value}"),
            What = T($"В {p[0]} на {p[1]} (профил {p[2]}) е добавено разширението „{value}“ ({p[3]}).") + (may.Count > 0 ? T(" Може да прави това:") + List(may) : ""),
            Why = T("Разширенията виждат страниците, които отваряш, а някои и паролите и бисквитките ти. Вредните често се представят за полезни."),
            Todo = T("Ако не си го добавил ти, махни го от страницата с разширения на браузъра."),
            Key = "extension|" + key.ToLowerInvariant(),
        });
    }
}
