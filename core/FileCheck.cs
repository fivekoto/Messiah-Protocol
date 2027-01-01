using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Messiah.Core;

/// <summary>
/// Optional, with your own key: a program's fingerprint (SHA-256) is looked up at a public file-checking service,
/// where many antivirus engines have already looked at files seen around the world. Only the fingerprint is sent,
/// never the file. Unsigned programs are checked when they first start or first reach the internet, and any program on
/// request. Free keys allow 4 lookups a minute and 500 a day; Messiah stays well under that.
/// </summary>
internal static class FileCheck
{
    private const string LookupUrl = "https://www.virustotal.com/api/v3/files/";
    public const string KeyPage = "https://www.virustotal.com/gui/my-apikey";

    private static SignalBus? bus;
    private static readonly BlockingCollection<(string Path, Proc? Proc)> Queue = new(200);
    private static readonly HashSet<string> Asked = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<DateTime> Recent = new();
    private static readonly object Gate = new();
    private static int today, todayCount;

    /// <summary>Asks the service about one fingerprint; the tests answer in its place.</summary>
    internal static Func<string, string, (HttpStatusCode Status, string Body)> Ask = (sha, key) =>
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("x-apikey", key);
        using var res = http.GetAsync(LookupUrl + sha).GetAwaiter().GetResult();
        return (res.StatusCode, res.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    };

    private static string KeyFile => Path.Combine(Paths.DataDir, "filecheck.key");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Messiah.FileCheck");

    public static void Start(SignalBus signals)
    {
        bus = signals;
        Steady.Start("FileCheck", () => Steady.Loop("FileCheck", TimeSpan.FromSeconds(3), Work, default, bus.Info), default, bus.Info, ThreadPriority.BelowNormal);
    }

    public static bool HasKey => File.Exists(KeyFile);

    /// <summary>Kept so only the guard (SYSTEM) can read it.</summary>
    public static void SetKey(string? key)
    {
        key = key?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            File.Delete(KeyFile);
            return;
        }
        if (key.Length is < 32 or > 128 || !key.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException(T("Това не прилича на ключ."));
        File.WriteAllBytes(KeyFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));
    }

    private static string? Key()
    {
        try { return HasKey ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), Entropy, DataProtectionScope.CurrentUser)) : null; }
        catch { return null; }
    }

    public static object State() => new { HasKey, Today = todayCount, KeyPage };

    // Someone who builds programs starts new ones all day: these leave the rest of the day's lookups to programs that go online.
    internal const int StartsPerDay = 250;

    /// <summary>On its own: an unsigned program, once per path while the guard runs.</summary>
    public static void Later(string path, Proc? p, bool start = false)
    {
        if (bus == null || !HasKey || bus.CurrentConfig.IsOff("known-bad-file"))
            return;
        if (start && today == DateTime.Today.DayOfYear && todayCount + Queue.Count >= StartsPerDay)
            return;
        lock (Asked)
            if (!Asked.Add(path))
                return;
        Queue.TryAdd((path, p));
    }

    /// <summary>From the window: check this file now and say what is known.</summary>
    public static Dictionary<string, object?> Now(string path)
    {
        if (!HasKey)
            throw new InvalidOperationException(T("Няма ключ: добави го в Настройки → Проверка на файлове."));
        if (!File.Exists(path))
            throw new FileNotFoundException(T("Файлът го няма: ") + path);
        return Describe(Look(path, fresh: true), path);
    }

    /// <summary>What is already known about this very file, without asking anyone; null when it was never checked or has changed since.</summary>
    public static Dictionary<string, object?>? Known(Store store, string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || store.GetFilePrint(path) is not { } print || print.Size != file.Length || print.Written != file.LastWriteTimeUtc.ToString("O"))
            return null;
        return store.GetFileCheck(print.Sha) is { } r ? Describe(r, path) : null;
    }

    private static void Work()
    {
        foreach (var (path, p) in Queue.GetConsumingEnumerable())
        {
            try
            {
                var r = Look(path, fresh: false);
                if (r != null && (int)(long)r["bad"]! > 0)
                    Raise(path, p, r);
            }
            catch (Exception) when (!File.Exists(path)) { } // a program that was there for a moment only
            catch (Exception ex)
            {
                lock (Asked)
                    Asked.Remove(path); // no answer this time: the next occasion asks again
                bus?.Info(T($"Проверка по отпечатък на {Path.GetFileName(path)}: {ex.Message}"));
            }
        }
    }

    /// <summary>The stored answer if it is younger than a week (or a day when asked), else a lookup.</summary>
    private static Dictionary<string, object?>? Look(string path, bool fresh)
    {
        string sha;
        var file = new FileInfo(path);
        var (size, written) = (file.Length, file.LastWriteTimeUtc.ToString("O"));
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            sha = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
        var store = bus!.Store;
        store.SetFilePrint(path, sha, size, written);
        if (store.GetFileCheck(sha) is { } known && DateTime.TryParse((string)known["checked"]!, out var at) &&
            DateTime.Now - at < (fresh ? TimeSpan.FromDays(1) : TimeSpan.FromDays(7)))
            return known;
        if (Key() is not { } key)
            return null;
        WaitForTurn();
        var (status, body) = Ask(sha, key);
        if (status == HttpStatusCode.NotFound)
            store.SetFileCheck(sha, known: false, 0, 0, 0, null);
        else if (status == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException(T("Ключът не е приет. Провери го в Настройки → Проверка на файлове."));
        else if ((int)status == 429)
            throw new InvalidOperationException(T("Лимитът на ключа за днес е изчерпан."));
        else
        {
            if ((int)status is < 200 or > 299)
                throw new HttpRequestException($"HTTP {(int)status}");
            var a = JsonNode.Parse(body)?["data"]?["attributes"];
            var stats = a?["last_analysis_stats"];
            int N(string name) => stats?[name]?.GetValue<int>() ?? 0;
            var engines = N("malicious") + N("suspicious") + N("harmless") + N("undetected");
            store.SetFileCheck(sha, known: true, N("malicious"), N("suspicious"), engines,
                a?["popular_threat_classification"]?["suggested_threat_label"]?.GetValue<string>());
        }
        return store.GetFileCheck(sha);
    }

    /// <summary>At most 4 a minute and 400 a day.</summary>
    private static void WaitForTurn()
    {
        lock (Gate)
        {
            if (today != DateTime.Today.DayOfYear)
            {
                today = DateTime.Today.DayOfYear;
                todayCount = 0;
            }
            if (todayCount >= 400)
                throw new InvalidOperationException(T("За днес проверките свършиха (400). Утре пак."));
            while (Recent.Count >= 4)
            {
                var wait = Recent.Peek().AddMinutes(1) - DateTime.Now;
                if (wait > TimeSpan.Zero)
                    Thread.Sleep(wait);
                Recent.Dequeue();
            }
            Recent.Enqueue(DateTime.Now);
            todayCount++;
        }
    }

    private static Dictionary<string, object?> Describe(Dictionary<string, object?>? r, string path)
    {
        var d = new Dictionary<string, object?> { ["path"] = path };
        if (r == null)
            return d;
        foreach (var (k, v) in r)
            d[k] = v;
        var bad = (int)(long)r["bad"]!;
        var odd = (int)(long)r["odd"]!;
        var engines = (int)(long)r["engines"]!;
        d["text"] = (long)r["known"]! == 0
            ? T("Този файл не е виждан досега. Това не значи, че е опасен: нови и собствени програми често са непознати.")
            : bad > 0
                ? T($"{bad} от {engines} проверки го смятат за вреден{(r["name"] is string n ? $" ({n})" : "")}.")
                : odd > 0 ? T($"Нито една проверка не го смята за вреден, {odd} го смятат за подозрителен.")
                : T($"Нито една от {engines} проверки не го смята за вреден.");
        return d;
    }

    private static void Raise(string path, Proc? p, Dictionary<string, object?> r)
    {
        var bad = (int)(long)r["bad"]!;
        var name = Path.GetFileName(path);
        bus!.Raise(new Signal
        {
            Kind = "known-bad-file", Severity = bad >= 3 ? Severity.Red : Severity.Yellow,
            Title = bad >= 3 ? T($"{name} е позната вредна програма") : T($"{name} е посочена като вредна от няколко проверки"),
            What = T($"{People.Short(path)}: {Describe(r, path)["text"]} Проверката е по отпечатъка на файла; самият файл не е изпращан никъде."),
            Why = bad >= 3
                ? T("Много антивирусни програми по света вече са видели този файл и го смятат за вреден.")
                : T("Една-две проверки понякога грешат с непознати програми, но е добре да знаеш."),
            Todo = bad >= 3
                ? T("Спри програмата, блокирай интернета ѝ и я изтрий. Смени паролите, ако е работила дълго.")
                : T("Ако не знаеш откъде е, не я пускай. Ако я познаваш, натисни „Това е нормално“."),
            Key = $"known-bad-file|{path.ToLowerInvariant()}|{r["sha"]}",
            Pid = p?.Pid ?? 0, Process = name, Image = path, Facts = p?.Facts(),
        });
    }
}
