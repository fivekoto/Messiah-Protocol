using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// Known bad addresses: public lists downloaded twice a day into Messiah's folder and looked up here, in memory.
/// Nothing about this computer is sent anywhere: the lists are only downloaded. Off with the "bad-address" rule.
/// </summary>
internal static class BadList
{
    /// <summary>What each list holds, as the signal says it. The address is where the list is downloaded from.</summary>
    private static readonly (string File, string Url, string What)[] Sources =
    {
        ("drop4.txt", "https://www.spamhaus.org/drop/drop_v4.json", T("мрежи, които се държат от престъпни групи")),
        ("drop6.txt", "https://www.spamhaus.org/drop/drop_v6.json", T("мрежи, които се държат от престъпни групи")),
        ("compromised.txt", "https://rules.emergingthreats.net/blockrules/compromised-ips.txt", T("заразени или пробити компютри")),
        ("c2.txt", "https://feodotracker.abuse.ch/downloads/ipblocklist_recommended.txt", T("сървъри, които управляват вредни програми")),
    };

    private static readonly TimeSpan Every = TimeSpan.FromHours(12);
    private static readonly Regex Address = new(@"(?<![\w.:])([0-9a-fA-F.:]{2,39})(?:/(\d{1,3}))?", RegexOptions.Compiled);

    private sealed record Table((uint From, uint To, int Src)[] V4, (UInt128 Net, int Bits, int Src)[] V6);

    private static Table table = new(Array.Empty<(uint, uint, int)>(), Array.Empty<(UInt128, int, int)>());
    private static DateTime loadedAt = DateTime.MinValue, fetchedAt = DateTime.MinValue;
    private static int busy;

    private static string Folder => Path.Combine(Paths.DataDir, "badlist");

    public static int Count => table.V4.Length + table.V6.Length;

    /// <summary>From the guard's loop: loads what is on disk, and downloads anew when the lists are old.</summary>
    public static void Tick(Config config)
    {
        if (config.IsOff("bad-address"))
            return;
        if (loadedAt == DateTime.MinValue)
            Load();
        if (DateTime.Now - fetchedAt < Every || Interlocked.Exchange(ref busy, 1) == 1)
            return;
        fetchedAt = DateTime.Now;
        _ = Task.Run(async () =>
        {
            try { await Fetch(); Load(); }
            finally { busy = 0; }
        });
    }

    private static async Task Fetch()
    {
        Directory.CreateDirectory(Folder);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Messiah");
        foreach (var (file, url, _) in Sources)
        {
            var path = Path.Combine(Folder, file);
            if (File.Exists(path) && DateTime.Now - File.GetLastWriteTime(path) < Every - TimeSpan.FromMinutes(30))
                continue;
            try
            {
                var text = await http.GetStringAsync(url);
                if (text.Length is > 0 and < 20_000_000)
                {
                    File.WriteAllText(path + ".new", text);
                    File.Move(path + ".new", path, overwrite: true);
                }
            }
            catch
            {
                // The old copy stays; the next try is in 12 hours.
            }
        }
    }

    private static void Load()
    {
        loadedAt = DateTime.Now;
        var v4 = new List<(uint, uint, int)>();
        var v6 = new List<(UInt128, int, int)>();
        for (var i = 0; i < Sources.Length; i++)
        {
            var path = Path.Combine(Folder, Sources[i].File);
            if (!File.Exists(path))
                continue;
            if (fetchedAt == DateTime.MinValue)
                fetchedAt = File.GetLastWriteTime(path); // a fresh copy on disk is not downloaded again at start
            foreach (var line in File.ReadLines(path))
            {
                if (line.StartsWith('#') || line.StartsWith(';'))
                    continue;
                foreach (Match m in Address.Matches(line))
                {
                    var text = m.Groups[1].Value;
                    // Only written-out addresses: a bare number ("1734300000") would also parse as one.
                    if (!(text.Count(c => c == '.') == 3 || text.Count(c => c == ':') >= 2) || !IPAddress.TryParse(text, out var ip))
                        continue;
                    var bits = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : -1;
                    if (ip.AddressFamily == AddressFamily.InterNetwork)
                    {
                        bits = bits is < 0 or > 32 ? 32 : bits;
                        if (bits < 8)
                            continue; // a list that would cover a whole part of the internet is a mistake
                        var from = BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes()) & (bits == 0 ? 0 : uint.MaxValue << (32 - bits));
                        v4.Add((from, from | (bits == 32 ? 0 : uint.MaxValue >> bits), i));
                    }
                    else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        bits = bits is < 0 or > 128 ? 128 : bits;
                        if (bits >= 16)
                            v6.Add((Mask(ToUInt128(ip), bits), bits, i));
                    }
                    break; // one address per line
                }
            }
        }
        v4.Sort();
        table = new Table(v4.ToArray(), v6.ToArray());
    }

    /// <summary>What the list says about this address, or null.</summary>
    public static string? Match(string address)
    {
        if (!IPAddress.TryParse(address, out var ip))
            return null;
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        var t = table;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var x = BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
            // The last range that starts at or before x; ranges are few and rarely nested, so look back a little.
            int lo = 0, hi = t.V4.Length - 1, at = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (t.V4[mid].From <= x) { at = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            for (var i = at; i >= 0 && i > at - 64; i--)
                if (x <= t.V4[i].To)
                    return Sources[t.V4[i].Src].What;
            return null;
        }
        var v = ToUInt128(ip);
        foreach (var (net, bits, src) in t.V6)
            if (Mask(v, bits) == net)
                return Sources[src].What;
        return null;
    }

    private static UInt128 ToUInt128(IPAddress ip) => BinaryPrimitives.ReadUInt128BigEndian(ip.GetAddressBytes());
    private static UInt128 Mask(UInt128 v, int bits) => bits >= 128 ? v : v & ~(UInt128.MaxValue >> bits);

    /// <summary>For the command line: load what is on disk now and look up addresses.</summary>
    public static int Cli(string[] addresses)
    {
        // --try <folder>: download into a folder of your own first (for a test; nothing of Messiah's is touched).
        if (addresses.Length > 1 && addresses[0] == "--try")
        {
            Paths.UseTestFolder(addresses[1]);
            Fetch().GetAwaiter().GetResult();
            addresses = addresses[2..];
        }
        Load();
        Console.WriteLine(T($"Списък: {Count} записа в {Folder}"));
        foreach (var a in addresses)
            Console.WriteLine($"  {a}: {Match(a) ?? T("не е в списъка")}");
        return 0;
    }
}
