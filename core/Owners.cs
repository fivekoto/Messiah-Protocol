using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// Whose an address is and in which country its network is registered, and which names belong to trackers.
/// Two public lists are downloaded once a week and looked up here, on this computer: nobody is asked about an
/// address. The addresses stay on disk (a mapped file, read where it is needed); of the tracking names only a
/// number each is kept in memory.
/// Sources: iptoasn.com (public domain) and EasyPrivacy by The EasyList authors, https://easylist.to/ (GPLv3+).
/// </summary>
internal static class Owners
{
    public sealed record Owner(string Name, string Country);

    private static readonly TimeSpan Every = TimeSpan.FromDays(7), RetryAfter = TimeSpan.FromHours(6);
    private static readonly (string File, string Url)[] Sources =
    {
        ("ip4.gz", "https://iptoasn.com/data/ip2asn-v4.tsv.gz"),
        ("ip6.gz", "https://iptoasn.com/data/ip2asn-v6.tsv.gz"),
        ("trackers.txt", "https://easylist.to/easylist/easyprivacy.txt"),
    };

    private static readonly object gate = new();
    private static Map? map;
    private static ulong[] trackers = Array.Empty<ulong>();
    private static DateTime triedAt = DateTime.MinValue;
    private static bool loaded;
    private static int busy;

    private static string Folder => Path.Combine(Paths.DataDir, "owners");
    private static string Built => Path.Combine(Folder, "owners.bin");
    private static string Names => Path.Combine(Folder, "trackers.txt");

    public static bool Ready { get { lock (gate) return map != null; } }
    public static int TrackerCount => trackers.Length;

    /// <summary>From the guard's loop: opens what is on disk, and downloads anew when it is a week old.</summary>
    public static void Tick(Config config)
    {
        if (!config.AddressLists || Volatile.Read(ref busy) == 1)
            return;
        if (!loaded)
        {
            loaded = true;
            Open();
        }
        var now = DateTime.UtcNow;
        if (now - triedAt < RetryAfter || (Fresh(Built, now) && Fresh(Names, now)) || Interlocked.Exchange(ref busy, 1) == 1)
            return;
        triedAt = now;
        _ = Task.Run(async () =>
        {
            try { await Fetch(); }
            catch { } // the old copy stays; the next try is in six hours
            finally { Volatile.Write(ref busy, 0); }
        });
    }

    private static bool Fresh(string path, DateTime now) => File.Exists(path) && now - File.GetLastWriteTimeUtc(path) < Every;

    private static async Task Fetch()
    {
        Directory.CreateDirectory(Folder);
        using var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None }) { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Messiah");
        foreach (var (file, url) in Sources)
        {
            await using var from = await http.GetStreamAsync(url);
            await using var to = File.Create(Path.Combine(Folder, file + ".new"));
            var buffer = new byte[81920];
            long all = 0;
            for (int n; (n = await from.ReadAsync(buffer)) > 0;)
            {
                if ((all += n) > 60_000_000)
                    throw new InvalidDataException(file);
                await to.WriteAsync(buffer.AsMemory(0, n));
            }
        }
        Install(Path.Combine(Folder, "ip4.gz.new"), Path.Combine(Folder, "ip6.gz.new"), Path.Combine(Folder, "trackers.txt.new"));
        File.Delete(Path.Combine(Folder, "ip4.gz.new"));
        File.Delete(Path.Combine(Folder, "ip6.gz.new"));
    }

    /// <summary>Takes the downloaded lists into use. A list that is cut short or empty is not taken: the old one stays.</summary>
    internal static void Install(string ip4, string ip6, string names, int least = 100_000)
    {
        Directory.CreateDirectory(Folder);
        if (ReadTrackers(names).Length < least / 10)
            throw new InvalidDataException(names);
        Build(ip4, ip6, Built + ".new", least);
        lock (gate)
        {
            map?.Dispose();
            map = null;
            File.Move(Built + ".new", Built, overwrite: true);
            File.Move(names, Names, overwrite: true);
        }
        File.SetLastWriteTimeUtc(Built, DateTime.UtcNow);
        File.SetLastWriteTimeUtc(Names, DateTime.UtcNow);
        Open();
    }

    internal static void Open()
    {
        try
        {
            var list = File.Exists(Names) ? ReadTrackers(Names) : Array.Empty<ulong>();
            lock (gate)
            {
                map?.Dispose();
                map = File.Exists(Built) ? new Map(Built) : null;
                trackers = list;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            lock (gate)
                map = null; // a damaged file: the next download replaces it
            try { File.Delete(Built); } catch { }
        }
    }

    // --- Whose an address is ---------------------------------------------------------------------------

    public static Owner? Of(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        Span<byte> b = stackalloc byte[16];
        if (!ip.TryWriteBytes(b, out _))
            return null;
        lock (gate)
            return ip.AddressFamily == AddressFamily.InterNetwork
                ? map?.Find4(BinaryPrimitives.ReadUInt32BigEndian(b))
                : map?.Find6(BinaryPrimitives.ReadUInt64BigEndian(b)); // networks are given out by /64 or bigger
    }

    // The number at the end goes up when names are written differently: an older file is then dropped and made anew.
    // The file: "MSO2", how many v4, v6 and owners; then v4 (start, owner), v6 (start, owner), where each owner's
    // text starts, and the texts ("US\tCloudflare"). A range goes on until the next one starts; owner 0 is nobody.
    private const uint Magic = 0x324F534D;

    private sealed class Map : IDisposable
    {
        private readonly MemoryMappedFile file;
        private readonly MemoryMappedViewAccessor view;
        private readonly int n4, n6, owners;
        private readonly long at6, atIndex, atText, length;

        public Map(string path)
        {
            length = new FileInfo(path).Length;
            file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (length >= 16)
                (n4, n6, owners) = (view.ReadInt32(4), view.ReadInt32(8), view.ReadInt32(12));
            at6 = 16 + 8L * n4;
            atIndex = at6 + 12L * n6;
            atText = atIndex + 4L * (owners + 1);
            if (length < 16 || view.ReadUInt32(0) != Magic || n4 < 0 || n6 < 0 || owners < 1 || atText > length || atText + view.ReadUInt32(atText - 4) != length)
            {
                Dispose();
                throw new InvalidDataException(path);
            }
        }

        public Owner? Find4(uint x)
        {
            int lo = 0, hi = n4 - 1, at = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >>> 1;
                if (view.ReadUInt32(16 + 8L * mid) <= x) { at = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return at < 0 ? null : Text(view.ReadInt32(16 + 8L * at + 4));
        }

        public Owner? Find6(ulong x)
        {
            int lo = 0, hi = n6 - 1, at = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >>> 1;
                if (view.ReadUInt64(at6 + 12L * mid) <= x) { at = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return at < 0 ? null : Text(view.ReadInt32(at6 + 12L * at + 8));
        }

        private Owner? Text(int owner)
        {
            if (owner <= 0 || owner >= owners)
                return null;
            var from = view.ReadUInt32(atIndex + 4L * owner);
            var to = view.ReadUInt32(atIndex + 4L * owner + 4);
            if (to <= from || atText + to > length || to - from > 1000)
                return null;
            var bytes = new byte[to - from];
            view.ReadArray(atText + from, bytes, 0, bytes.Length);
            var text = Encoding.UTF8.GetString(bytes);
            var tab = text.IndexOf('\t');
            return new Owner(text[(tab + 1)..], text[..tab]);
        }

        public void Dispose()
        {
            view.Dispose();
            file.Dispose();
        }
    }

    private static void Build(string ip4, string ip6, string into, int least)
    {
        var known = new Dictionary<string, int>();
        var texts = new List<string> { "" };
        int Id(string number, string country, string name)
        {
            if (number == "0")
                return 0;
            var text = (country.Length == 2 ? country : "") + "\t" + Company(name);
            if (known.TryGetValue(text, out var id))
                return id;
            known[text] = texts.Count;
            texts.Add(text);
            return texts.Count - 1;
        }

        using var file = File.Create(into);
        using var w = new BinaryWriter(file);
        w.Write(Magic);
        w.Write(0L);
        w.Write(0);
        var n4 = 0;
        var last = -1;
        long next = 0;
        void Put4(uint start, int id)
        {
            if (id == last)
                return;
            w.Write(start);
            w.Write(id);
            last = id;
            n4++;
        }
        var rows = 0;
        foreach (var p in Rows(ip4))
        {
            uint from = BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(p[0]).GetAddressBytes()), to = BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(p[1]).GetAddressBytes());
            if (from < next || to < from)
                throw new InvalidDataException(p[0]);
            if (from > next)
                Put4((uint)next, 0);
            Put4(from, Id(p[2], p[3], p[4]));
            next = (long)to + 1;
            rows++;
        }
        if (next <= uint.MaxValue)
            Put4((uint)next, 0);

        var n6 = 0;
        last = -1;
        ulong? before = null;
        foreach (var p in Rows(ip6))
        {
            var from = BinaryPrimitives.ReadUInt64BigEndian(IPAddress.Parse(p[0]).GetAddressBytes());
            var id = Id(p[2], p[3], p[4]);
            rows++;
            if (id == last || from == before)
                continue; // the same owner goes on, or a piece smaller than a /64
            if (from < before)
                throw new InvalidDataException(p[0]);
            w.Write(from);
            w.Write(id);
            (last, before) = (id, from);
            n6++;
        }
        if (rows < least)
            throw new InvalidDataException(ip4);

        uint offset = 0;
        var bytes = texts.Select(Encoding.UTF8.GetBytes).ToList();
        foreach (var b in bytes)
        {
            w.Write(offset);
            offset += (uint)b.Length;
        }
        w.Write(offset);
        foreach (var b in bytes)
            w.Write(b);
        w.Seek(4, SeekOrigin.Begin);
        w.Write(n4);
        w.Write(n6);
        w.Write(bytes.Count);
    }

    private static IEnumerable<string[]> Rows(string gz)
    {
        using var from = new StreamReader(new GZipStream(File.OpenRead(gz), CompressionMode.Decompress), Encoding.UTF8);
        while (from.ReadLine() is { } line)
        {
            var p = line.Split('\t', 5);
            if (p.Length == 5)
                yield return p;
        }
    }

    private static readonly Regex Legal = new(@"[\s,]+(inc|llc|ltd|limited|corp|corporation|co|company|gmbh|ag|sa|s\.a|b\.v|bv|pbc|plc|ab|as|oy|srl|s\.r\.l|sp\. z o\.o|pte|pty|ead|ad|eood|ood|international)\.?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // "A1XX_NET A1 Example": the handle only says the start of the name again.
    private static readonly Regex Same = new(@"^([A-Z0-9]{2,})[A-Z0-9_.-]* (?=(?i:\1)\b)", RegexOptions.Compiled);
    private static readonly Regex Handle = new(@"^[A-Z0-9][A-Z0-9_.-]*(-[A-Z0-9_.-]+|\d) (?=\S)", RegexOptions.Compiled);

    /// <summary>"CLOUDFLARENET - Cloudflare, Inc." → "Cloudflare"; "AKAMAI-ASN1 Akamai International B.V." → "Akamai".</summary>
    internal static string Company(string name)
    {
        name = name.Trim();
        var dash = name.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && dash + 3 < name.Length)
            name = name[(dash + 3)..].Trim();
        else
            name = Same.IsMatch(name) ? Same.Replace(name, "") : Handle.Replace(name, "");
        for (var i = 0; i < 3; i++)
        {
            var shorter = Legal.Replace(name, "").TrimEnd(',', ' ');
            if (shorter.Length < 2 || shorter == name)
                break;
            name = shorter;
        }
        return Rules.Cut(name.Replace('\t', ' '), 60);
    }

    // --- Trackers --------------------------------------------------------------------------------------

    // Known for this and not in the list: it is made for browsers, not for programs. Any name with "telemetry" in it
    // counts too, because it says so itself.
    private static readonly string[] Also =
        { "doubleclick.net", "googleadservices.com", "app-measurement.com", "events.data.microsoft.com", "hexagon-cdn.com" };

    private static readonly Regex WholeSite = new(@"^\|\|([a-z0-9-]+(?:\.[a-z0-9-]+)+)\^(?:\$(.+))?$", RegexOptions.Compiled);

    private static ulong[] ReadTrackers(string path)
    {
        var all = new HashSet<ulong>(Also.Select(a => Hash(a)));
        foreach (var line in File.ReadLines(path))
        {
            // Only rules for a whole site, wherever it is met: not for one page of it or only on some other site.
            var m = WholeSite.Match(line);
            if (!m.Success || m.Groups[2].Success && !m.Groups[2].Value.Split(',').All(o => o is "third-party" or "script" or "xmlhttprequest" or "image" or "ping"))
                continue;
            if (m.Groups[2].Success && !m.Groups[2].Value.Split(',').Contains("third-party"))
                continue;
            all.Add(Hash(m.Groups[1].Value));
        }
        var sorted = all.ToArray();
        Array.Sort(sorted);
        return sorted;
    }

    public static bool IsTracker(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        var list = trackers;
        if (list.Length == 0)
            return false;
        if (name.Contains("telemetry", StringComparison.OrdinalIgnoreCase))
            return true;
        for (var rest = name.AsSpan().TrimEnd('.'); ;)
        {
            if (Array.BinarySearch(list, Hash(rest)) >= 0)
                return true;
            var dot = rest.IndexOf('.');
            if (dot < 0)
                return false;
            rest = rest[(dot + 1)..];
        }
    }

    private static ulong Hash(ReadOnlySpan<char> name)
    {
        var h = 14695981039346656037UL;
        foreach (var c in name)
            h = (h ^ char.ToLowerInvariant(c)) * 1099511628211UL;
        return h;
    }

    /// <summary>For the command line: addresses or names; "--try folder" uses the lists already in that folder.</summary>
    public static int Cli(string[] what)
    {
        if (what.Length > 1 && what[0] == "--try")
        {
            Paths.UseTestFolder(Path.Combine(what[1], "data"));
            string Copy(string f) { Directory.CreateDirectory(Folder); var to = Path.Combine(Folder, f + ".new"); File.Copy(Path.Combine(what[1], f), to, true); return to; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var made = GC.GetTotalAllocatedBytes();
            Install(Copy("ip4.gz"), Copy("ip6.gz"), Copy("trackers.txt"));
            Console.WriteLine($"build {clock.ElapsedMilliseconds} ms, made {(GC.GetTotalAllocatedBytes() - made) / 1048576} MB, file {new FileInfo(Built).Length / 1024} KB, trackers {TrackerCount}");
            GC.Collect();
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            var some = new Random(1);
            var ips = Enumerable.Range(0, 100_000).Select(_ => new IPAddress((uint)some.NextInt64(uint.MaxValue))).ToArray();
            clock.Restart();
            var found = ips.Count(ip => Of(ip) != null);
            Console.WriteLine($"100000 lookups {clock.ElapsedMilliseconds} ms ({found} owned), kept {GC.GetTotalMemory(true) / 1024} KB");
            clock.Restart();
            for (var i = 0; i < 100_000; i++) IsTracker("a.b.example.com");
            Console.WriteLine($"100000 names {clock.ElapsedMilliseconds} ms");
            what = what[2..];
        }
        else
            Open();
        foreach (var w in what)
            Console.WriteLine($"  {w}: " + (IPAddress.TryParse(w, out var ip) ? Of(ip) is { } o ? $"{o.Name} · {o.Country}" : "?" : IsTracker(w) ? "tracker" : "-"));
        return 0;
    }
}
