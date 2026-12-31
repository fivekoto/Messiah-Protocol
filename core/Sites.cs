using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// The sites you have an account at, and whether they have leaked. The whole public list of known leaks is
/// downloaded and looked up here, so nobody learns which sites are yours; no password or e-mail is ever asked for.
/// Nothing is downloaded until you name a site or open the page.
/// Source: Have I Been Pwned, https://haveibeenpwned.com (CC BY 4.0).
/// </summary>
internal static class Sites
{
    /// <summary>One known leak, as kept on the disk. Lost: what was in it, of the kinds in <see cref="Kinds"/>.</summary>
    public sealed record Leak(string Name, string Title, string Domain, string Date, string[] Lost, bool Sure);

    /// <summary>One of your sites. Done: the leaks you have dealt with. Told: those you know of already.</summary>
    public sealed class Mine
    {
        public string Domain { get; set; } = "";
        public HashSet<string> Done { get; set; } = new();
        public HashSet<string> Told { get; set; } = new();
        /// <summary>Added before there was a list: what the first list says is not news.</summary>
        public bool Blind { get; set; }
    }

    private const string Url = "https://haveibeenpwned.com/api/v3/breaches";
    private static readonly TimeSpan Every = TimeSpan.FromDays(1), RetryAfter = TimeSpan.FromHours(3);
    private static readonly object gate = new();
    private static int busy;
    private static DateTime triedAt = DateTime.MinValue, toldFor = DateTime.MinValue;

    private static string File_ => Path.Combine(Paths.DataDir, "leaks.json");

    // The kinds worth saying, the worst first. The others (genders, job titles...) change nothing in what you do.
    private static readonly (string Kind, string[] Classes)[] Kinds =
    {
        ("password", new[] { "Passwords", "Historical passwords", "Passwords history" }),
        ("card", new[] { "Credit cards", "Credit card CVV", "Credit card details", "Bank card numbers", "Partial credit card data" }),
        ("bank", new[] { "Bank account numbers" }),
        ("id", new[] { "Government issued IDs", "Government IDs", "National IDs", "Partial government issued IDs", "Social security numbers", "Passport numbers", "Taxation records" }),
        ("mail", new[] { "Email addresses" }),
        ("phone", new[] { "Phone numbers" }),
        ("address", new[] { "Physical addresses" }),
        ("birth", new[] { "Dates of birth", "Years of birth" }),
        ("messages", new[] { "Private messages" }),
    };

    internal static string[] Lost(HashSet<string> classes) => Kinds.Where(k => k.Classes.Any(classes.Contains)).Select(k => k.Kind).ToArray();

    internal static string Word(string kind) => kind switch
    {
        "password" => T("пароли"), "card" => T("банкови карти"), "bank" => T("банкови сметки"), "id" => T("лични документи"), "mail" => T("имейли"),
        "phone" => T("телефони"), "address" => T("адреси"), "birth" => T("рождени дати"), _ => T("лични съобщения"),
    };

    // --- The list ---------------------------------------------------------------------------------------

    /// <summary>From the guard's loop. With no site of yours it does nothing at all.</summary>
    public static void Tick(Config config, Store store, SignalBus bus)
    {
        if (config.IsOff("site-leak") || Of(store).Count == 0)
            return;
        Refresh();
        var stamp = Stamp();
        if (stamp == toldFor || stamp == DateTime.MinValue)
            return;
        toldFor = stamp;
        foreach (var s in News(store))
            bus.Raise(s);
    }

    private static DateTime Stamp() => File.Exists(File_) ? File.GetLastWriteTimeUtc(File_) : DateTime.MinValue;

    /// <summary>Downloads the list when it is a day old; true while that goes on.</summary>
    public static bool Refresh()
    {
        if (Volatile.Read(ref busy) == 1)
            return true;
        var now = DateTime.UtcNow;
        if (now - Stamp() < Every || now - triedAt < RetryAfter || Interlocked.Exchange(ref busy, 1) == 1)
            return false;
        triedAt = now;
        _ = Task.Run(async () =>
        {
            try
            {
                using var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = 20_000_000 };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Messiah");
                Install(await http.GetStringAsync(Url));
            }
            catch { } // the old copy stays; the next try is in three hours
            finally { Volatile.Write(ref busy, 0); }
        });
        return true;
    }

    /// <summary>Takes a downloaded list into use, only what is needed of it. One that is cut short is not taken.</summary>
    internal static void Install(string json, int least = 500)
    {
        var kept = new List<Leak>();
        using (var doc = JsonDocument.Parse(json))
            foreach (var x in doc.RootElement.EnumerateArray())
            {
                string Text(string name) => x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                bool Is(string name) => x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
                // Not a leak of that site: made up, withdrawn, lists for spam, what viruses gathered.
                if (Clean(Text("Domain")) is not { } domain || Is("IsFabricated") || Is("IsRetired") || Is("IsSpamList") || Is("IsMalware") || Is("IsStealerLog"))
                    continue;
                var classes = x.GetProperty("DataClasses").EnumerateArray().Select(c => c.GetString()).ToHashSet();
                kept.Add(new(Text("Name"), Cut(Text("Title"), 80), domain, Text("BreachDate"), Lost(classes!), Is("IsVerified")));
            }
        if (kept.Count < least)
            throw new InvalidDataException("the list is too short");
        File.WriteAllText(File_ + ".new", JsonSerializer.Serialize(kept));
        File.Move(File_ + ".new", File_, overwrite: true);
    }

    /// <summary>Read from the disk when asked for: it is needed rarely and need not stay in memory.</summary>
    private static List<Leak> All()
    {
        try { return File.Exists(File_) ? JsonSerializer.Deserialize<List<Leak>>(File.ReadAllText(File_)) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    // --- Your sites -------------------------------------------------------------------------------------

    /// <summary>"https://www.Example.com/login" → example.com; null when it is not the name of a site.</summary>
    internal static string? Clean(string typed)
    {
        var s = typed.Trim().ToLowerInvariant();
        if (s.IndexOf("://", StringComparison.Ordinal) is >= 0 and var at)
            s = s[(at + 3)..];
        s = s.Split('/', '?', '#', ':')[0];
        s = s[(s.LastIndexOf('@') + 1)..].TrimEnd('.');
        if (s.StartsWith("www."))
            s = s[4..];
        if (s == "x.com")
            s = "twitter.com"; // the list knows it by its old name
        return s.Length is > 3 and <= 100 && s.Contains('.') && !s.Contains("..") && s[0] != '.' && s.All(c => char.IsLetterOrDigit(c) || c is '.' or '-') && s.Split('.')[^1].Any(char.IsLetter) ? s : null;
    }

    /// <summary>The same site: one is the other, or a part of it (mail.example.com and example.com).</summary>
    internal static bool Same(string a, string b) => a == b || a.EndsWith("." + b, StringComparison.Ordinal) || b.EndsWith("." + a, StringComparison.Ordinal);

    private static List<Mine> Of(Store store)
    {
        try { return JsonSerializer.Deserialize<List<Mine>>(store.GetState("sites") ?? "[]") ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static void Keep(Store store, List<Mine> mine) => store.SetState("sites", JsonSerializer.Serialize(mine));

    public static void Add(Store store, string typed)
    {
        var domain = Clean(typed) ?? throw new ArgumentException(T("Напиши адреса на сайта, например example.com."));
        lock (gate)
        {
            var mine = Of(store);
            if (mine.Any(m => m.Domain == domain))
                return;
            if (mine.Count >= 300)
                throw new ArgumentException(T("Повече от 300 сайта не се помнят."));
            var all = All();
            // What is known today is shown at once on the page; only what comes later is a signal.
            mine.Add(new Mine { Domain = domain, Blind = all.Count == 0, Told = all.Where(l => Same(domain, l.Domain)).Select(l => l.Name).ToHashSet() });
            Keep(store, mine);
        }
    }

    public static void Remove(Store store, string domain)
    {
        lock (gate)
            Keep(store, Of(store).Where(m => m.Domain != domain).ToList());
    }

    /// <summary>You changed the password there: today's leaks are behind you, a later one is not.</summary>
    public static void Done(Store store, string domain, bool on)
    {
        lock (gate)
        {
            var mine = Of(store);
            if (mine.FirstOrDefault(m => m.Domain == domain) is not { } m)
                return;
            m.Done = on ? All().Where(l => Same(domain, l.Domain)).Select(l => l.Name).ToHashSet() : new();
            Keep(store, mine);
        }
    }

    /// <summary>load: the page is open, so the list is wanted; the start page only looks at what is here.</summary>
    public static object State(Store store, bool load)
    {
        var loading = load && Refresh();
        var mine = Of(store);
        var all = load || mine.Count > 0 ? All() : new();
        return new
        {
            Loading = loading && all.Count == 0, Known = all.Count, At = all.Count > 0 ? Stamp().ToLocalTime().ToString("O") : null,
            Sites = mine.Select(m =>
            {
                var leaks = all.Where(l => Same(m.Domain, l.Domain)).OrderByDescending(l => l.Date, StringComparer.Ordinal).ToList();
                return new { m.Domain, Leaks = leaks.Select(l => new { l.Title, l.Date, l.Lost, l.Sure }), Done = leaks.Count > 0 && leaks.All(l => m.Done.Contains(l.Name)) };
            }).OrderBy(s => s.Done || !s.Leaks.Any()).ThenBy(s => s.Domain, StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>While you type: sites from the list by name. The rest can be added by their address.</summary>
    public static object Find(string q)
    {
        q = q.Trim().ToLowerInvariant();
        return q.Length < 2 ? Array.Empty<object>() : All().Where(l => l.Domain.Contains(q) || l.Title.ToLowerInvariant().Contains(q))
            .OrderBy(l => l.Domain.StartsWith(q) ? 0 : l.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 1 : 2).ThenBy(l => l.Domain.Length)
            .DistinctBy(l => l.Domain).Take(6).Select(l => (object)new { l.Domain, l.Title }).ToArray();
    }

    /// <summary>Leaks of your sites that were not in the list before; each is told once.</summary>
    internal static List<Signal> News(Store store)
    {
        var told = new List<Signal>();
        lock (gate)
        {
            var (mine, all) = (Of(store), All());
            if (all.Count == 0)
                return told;
            var changed = false;
            foreach (var m in mine)
            {
                foreach (var l in all.Where(l => Same(m.Domain, l.Domain) && m.Told.Add(l.Name)))
                {
                    changed = true;
                    if (!m.Blind)
                        told.Add(Make(m.Domain, l));
                }
                changed |= m.Blind;
                m.Blind = false;
            }
            if (changed)
                Keep(store, mine);
        }
        return told;
    }

    private static Signal Make(string domain, Leak l)
    {
        var lost = string.Join(", ", l.Lost.Select(Word));
        var password = l.Lost.Contains("password");
        var when = DateTime.TryParse(l.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? $"{d:MM.yyyy}" : l.Date;
        return new Signal
        {
            Kind = "site-leak", Severity = Severity.Yellow, Learnable = false,
            Title = T($"Изтекли са данни от {domain}"),
            What = (lost.Length > 0 ? T($"Изтекли са: {lost}.") : T("Не се знае точно какво е изтекло.")) + T($" Станало е през {when}.") + (l.Sure ? "" : T(" Още не е потвърдено.")),
            Why = T("Отбелязал си, че имаш профил там. Каквото изтече от един сайт, се пробва и в другите."),
            Todo = password ? T("Смени си паролата там и навсякъде, където е същата. Влизай от самия сайт, не от линк в писмо.")
                            : T("Паролите не са сред изтеклото. Внимавай с писма и обаждания от хора, които знаят неща за теб."),
            Key = $"site-leak|{domain}|{l.Name.ToLowerInvariant()}",
        };
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
