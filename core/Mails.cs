using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// In which known leaks an e-mail address is. The address is sent to XposedOrNot (https://xposedornot.com, free for
/// open-source tools, credited in the window), and only when you press the button. One you asked to be remembered is
/// kept encrypted, readable by the guard alone, and asked about once a day; a new leak is a signal.
/// </summary>
internal static class Mails
{
    /// <summary>One leak the address is in. Site: its address, or the name of the leak when it has none. Date: only the year is known.</summary>
    public sealed record Leak(string Name, string Site, string Date, string[] Lost, bool Sure);

    public sealed record Answer(string State, List<Leak> Leaks); // State: leaked, clean, busy, failed

    public sealed class Kept
    {
        public string Address { get; set; } = "";
        public DateTime At { get; set; }
        public DateTime Tried { get; set; }
        public List<Leak> Leaks { get; set; } = new();
    }

    private const string Url = "https://api.xposedornot.com/v1/breach-analytics?email=";
    private const int Most = 5;
    private static readonly TimeSpan Every = TimeSpan.FromDays(1), RetryAfter = TimeSpan.FromHours(3);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Messiah.Mails");
    private static readonly object gate = new();
    private static int busy;
    private static List<Kept>? kept;

    private static string File_ => Path.Combine(Paths.DataDir, "mails.bin");

    /// <summary>Asks the service about one address; the tests answer in its place.</summary>
    internal static Func<string, (HttpStatusCode Status, string Body)> Ask = address =>
    {
        using var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 5_000_000 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Messiah");
        using var res = http.GetAsync(Url + Uri.EscapeDataString(address)).GetAwaiter().GetResult();
        return (res.StatusCode, res.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    };

    /// <summary>The address as it is asked about; null when it is not one. The service itself says "not found" to nonsense.</summary>
    internal static string? Clean(string typed)
    {
        var s = typed.Trim().ToLowerInvariant();
        var at = s.IndexOf('@');
        return at is > 0 and <= 64 && at == s.LastIndexOf('@') && s.Length <= 200 && !s.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '<' or '>' or '"' or ',' or ';')
            && Sites.Clean(s[(at + 1)..]) is { } domain && (domain == s[(at + 1)..] || s.EndsWith("@x.com") || s[(at + 1)..] == "www." + domain) ? s : null;
    }

    /// <summary>"Clean" only when the service says so in words; anything unexpected is "failed".</summary>
    internal static Answer Read(HttpStatusCode status, string body)
    {
        if (status == HttpStatusCode.TooManyRequests)
            return new("busy", new());
        if (status != HttpStatusCode.OK)
            return new("failed", new());
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ExposedBreaches", out var found))
                return new("failed", new());
            if (found.ValueKind == JsonValueKind.Null)
                return new(root.TryGetProperty("BreachesSummary", out var sum) && sum.TryGetProperty("site", out var site) && site.GetString() == "" ? "clean" : "failed", new());
            var leaks = new List<Leak>();
            foreach (var x in found.GetProperty("breaches_details").EnumerateArray())
            {
                string Text(string name) => x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                if (Text("breach") is not { Length: > 0 and <= 100 } name)
                    continue;
                var year = Text("xposed_date") is { Length: 4 } y && y.All(char.IsAsciiDigit) ? y : "";
                leaks.Add(new(name, Sites.Clean(Text("domain")) ?? name, year, Sites.Lost(Text("xposed_data").Split(';', StringSplitOptions.TrimEntries).ToHashSet()), Text("verified") != "No"));
            }
            return leaks.Count > 0 ? new("leaked", Sorted(leaks)) : new("failed", new());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return new("failed", new()); }
    }

    // Where a password went first, then the newest.
    private static List<Leak> Sorted(IEnumerable<Leak> leaks) =>
        leaks.OrderBy(l => l.Lost.Contains("password") ? 0 : 1).ThenByDescending(l => l.Date, StringComparer.Ordinal).ToList();

    private static Answer Look(string address)
    {
        try
        {
            var (status, body) = Ask(address);
            return Read(status, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException) { return new("failed", new()); }
    }

    // --- From the window --------------------------------------------------------------------------------

    public static object Check(string typed, bool remember)
    {
        var address = Clean(typed) ?? throw new ArgumentException(T("Това не прилича на имейл."));
        lock (gate)
            if (remember && All().Count >= Most && All().All(k => k.Address != address))
                throw new ArgumentException(T("Повече от 5 имейла не се помнят."));
        var answer = Look(address);
        if (answer.State is "leaked" or "clean")
            lock (gate)
            {
                var k = All().FirstOrDefault(k => k.Address == address);
                if (k == null && remember)
                    All().Add(k = new Kept { Address = address });
                if (k != null)
                {
                    // You are looking at the answer now, so nothing in it is news later.
                    (k.At, k.Tried, k.Leaks) = (DateTime.Now, DateTime.Now, answer.Leaks);
                    Save();
                }
            }
        return new { Address = address, answer.State, answer.Leaks, Kept = State() };
    }

    public static object Forget(string address)
    {
        lock (gate)
        {
            All().RemoveAll(k => k.Address == address);
            Save();
        }
        return State();
    }

    public static object State()
    {
        lock (gate)
            return All().Select(k => new { k.Address, At = k.At.ToString("O"), Leaks = k.Leaks.ToList() }).ToList();
    }

    // --- Once a day, for the remembered ones -----------------------------------------------------------

    /// <summary>From the guard's loop. With nothing remembered it does nothing at all.</summary>
    public static void Tick(Config config, SignalBus bus)
    {
        if (config.IsOff("mail-leak"))
            return;
        var now = DateTime.Now;
        string? next;
        lock (gate)
            next = All().FirstOrDefault(k => Due(k, now))?.Address;
        if (next == null || Interlocked.Exchange(ref busy, 1) == 1)
            return;
        _ = Task.Run(() =>
        {
            try
            {
                if (Again(next, now) is { } s)
                    bus.Raise(s);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { }
            finally { Volatile.Write(ref busy, 0); }
        });
    }

    internal static bool Due(Kept k, DateTime now) => now - k.At >= Every && now - k.Tried >= RetryAfter;

    /// <summary>Asks again about a remembered address; a signal when it is in leaks it was not in before.</summary>
    internal static Signal? Again(string address, DateTime now)
    {
        lock (gate)
        {
            if (All().FirstOrDefault(k => k.Address == address) is not { } k)
                return null;
            k.Tried = now;
        }
        var answer = Look(address);
        if (answer.State is not ("leaked" or "clean"))
            return null;
        lock (gate)
        {
            if (All().FirstOrDefault(k => k.Address == address) is not { } k)
                return null; // forgotten meanwhile
            var news = answer.Leaks.Where(l => k.Leaks.All(o => o.Name != l.Name)).ToList();
            // What is gone from one answer and back in the next is not news: only added to.
            k.Leaks = Sorted(answer.Leaks.Concat(k.Leaks.Where(o => answer.Leaks.All(l => l.Name != o.Name))));
            k.At = now;
            Save();
            return news.Count > 0 ? Make(address, news) : null;
        }
    }

    private static Signal Make(string address, List<Leak> news)
    {
        var one = news.Count == 1 ? news[0] : null;
        var lines = news.Take(8).Select(l => "• " + l.Site + (l.Date.Length > 0 ? $" ({l.Date})" : "") + (l.Lost.Length > 0 ? ": " + string.Join(", ", l.Lost.Select(Sites.Word)) : ""));
        return new Signal
        {
            Kind = "mail-leak", Severity = Severity.Yellow, Learnable = false,
            Title = one != null ? T($"Имейлът ти е изтекъл от {one.Site}") : T($"Имейлът ти е изтекъл от {news.Count} места"),
            What = T($"Имейлът {Masked(address)} се появи в нови течове. Какво е изтекло заедно с него:") + "\n" + string.Join("\n", lines) + (news.Count > 8 ? "\n" + T($"• и още {news.Count - 8}") : ""),
            Why = T("Който има тези данни, пробва същия имейл и парола в други сайтове и пише правдоподобни писма."),
            Todo = news.Any(l => l.Lost.Contains("password"))
                ? T("Смени си паролата там и навсякъде, където е същата. Влизай от самия сайт, не от линк в писмо.")
                : T("Паролите не са сред изтеклото. Внимавай с писма и обаждания от хора, които знаят неща за теб."),
            Key = $"mail-leak|{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address)))[..12]}|{string.Join(",", news.Select(l => l.Name).Order(StringComparer.Ordinal).Take(8))}",
        };
    }

    /// <summary>Signals are kept in the open, so the whole address does not go into them: iv…@example.com.</summary>
    internal static string Masked(string address)
    {
        var at = address.IndexOf('@');
        return address[..Math.Min(at > 3 ? 2 : 1, at)] + "…" + address[at..];
    }

    // --- Kept so that only the guard can read them ------------------------------------------------------

    private static List<Kept> All()
    {
        if (kept != null)
            return kept;
        try { return kept = File.Exists(File_) ? JsonSerializer.Deserialize<List<Kept>>(ProtectedData.Unprotect(File.ReadAllBytes(File_), Entropy, DataProtectionScope.CurrentUser)) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or CryptographicException or IOException or UnauthorizedAccessException) { return kept = new(); }
    }

    private static void Save()
    {
        if (All().Count == 0)
        {
            File.Delete(File_);
            return;
        }
        File.WriteAllBytes(File_ + ".new", ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(All()), Entropy, DataProtectionScope.CurrentUser));
        File.Move(File_ + ".new", File_, overwrite: true);
    }

    /// <summary>For the tests: read the file again, as after a restart.</summary>
    internal static void Reopen() { lock (gate) kept = null; }
}
