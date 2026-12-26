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

    private Dictionary<string, string>? cached;
    private DateTime cachedAt;

    protected override Dictionary<string, string> Look()
    {
        if (cached != null && DateTime.Now - cachedAt < TimeSpan.FromMinutes(1))
            return cached;
        var look = new Dictionary<string, string>();
        foreach (var person in People.Profiles)
        {
            var who = Path.GetFileName(person.Home);
            foreach (var (browser, folder) in Chromium)
            {
                var root = Path.Combine(person.Home, folder);
                if (!Directory.Exists(root))
                    continue;
                // Opera keeps one profile in the folder itself; the others have Default and "Profile N".
                var profiles = Directory.Exists(Path.Combine(root, "Extensions")) ? new[] { root }
                    : Directory.EnumerateDirectories(root).Where(d => Directory.Exists(Path.Combine(d, "Extensions"))).ToArray();
                foreach (var profile in profiles)
                    foreach (var ext in SafeDirs(Path.Combine(profile, "Extensions")))
                    {
                        var id = Path.GetFileName(ext);
                        if (id == "Temp" || SafeDirs(ext).OrderByDescending(d => d).FirstOrDefault() is not { } version)
                            continue;
                        look[$"{browser}|{who}|{Path.GetFileName(profile)}|{id}"] = ChromiumName(version) ?? id;
                    }
            }
            foreach (var profile in SafeDirs(Path.Combine(person.Home, @"AppData\Roaming\Mozilla\Firefox\Profiles")))
                foreach (var (id, name) in FirefoxAddons(Path.Combine(profile, "extensions.json")))
                    look[$"Firefox|{who}|{Path.GetFileName(profile)}|{id}"] = name;
        }
        cached = look;
        cachedAt = DateTime.Now;
        return look;
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToList() : Enumerable.Empty<string>(); }
        catch { return Enumerable.Empty<string>(); }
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
    private static IEnumerable<(string Id, string Name)> FirefoxAddons(string file)
    {
        var found = new List<(string, string)>();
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
                found.Add((id, name ?? id));
            }
        }
        catch { }
        return found;
    }

    protected override void Added(string key, string value)
    {
        var p = key.Split('|');
        Bus.Raise(new Signal
        {
            Kind = "extension", Severity = Severity.Yellow, Learnable = true,
            Title = T($"Ново разширение в {p[0]}: {value}"),
            What = T($"В {p[0]} на {p[1]} (профил {p[2]}) е добавено разширението „{value}“ ({p[3]})."),
            Why = T("Разширенията виждат страниците, които отваряш, а някои и паролите и бисквитките ти. Вредните често се представят за полезни."),
            Todo = T("Ако не си го добавил ти, махни го от страницата с разширения на браузъра."),
            Key = "extension|" + key.ToLowerInvariant(),
        });
    }
}
