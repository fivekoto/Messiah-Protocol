using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// The name a device on the local network gives itself, and its model if it tells one, so the Devices page says
/// "Living-room-TV" and not only the maker of its network card. Asked only on the local network, all devices at once:
///   1. mDNS: the device itself, for the name of its address and what it offers (phones, Macs, printers, TVs);
///   2. UPnP: the device itself, for the short description it publishes (TVs, routers);
///   3. NetBIOS, then DNS: only the ones still without a name (Windows computers; a router that keeps names).
/// A phone that sleeps answers late or not at all, so the question is repeated and asked again later.
/// A device can call itself anything, so this is a name to recognise it by, not proof of what it is. You can also
/// name a device yourself; that name always wins. Remembered in the state "deviceNames".
/// </summary>
internal static class DeviceNames
{
    private const int Form = 2; // raised when more is asked: what was learned before is asked again

    private sealed record Entry(string? Name, string? How, DateTime At, string? Model = null, string? Kind = null, string? Given = null, int Form = 0);

    /// <summary>What a device told about itself in one round of questions.</summary>
    internal sealed class Said
    {
        public string? Host, Friendly, Model, How;
        public readonly HashSet<string> Offers = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Pages = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly ConcurrentDictionary<string, Entry> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<(string Mac, string Ip)> Queue = new();
    private static readonly ConcurrentDictionary<string, byte> Queued = new(StringComparer.OrdinalIgnoreCase);
    private static Store? store;
    private static int busy;
    private static readonly TimeSpan Again = TimeSpan.FromHours(24);
    private static readonly TimeSpan AgainNoName = TimeSpan.FromHours(1);
    private static readonly TimeSpan AgainWatched = TimeSpan.FromMinutes(2);

    public static void Load(Store s)
    {
        store = s;
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, Entry>>(s.GetState("deviceNames") ?? "{}");
            foreach (var (mac, e) in saved ?? new())
                Known[mac] = e;
        }
        catch { }
    }

    /// <summary>What is remembered of a device: the name you gave it, the one it gives itself and how it was learned.</summary>
    public static (string? Name, string? How, string? Model, string? Kind, string? Given) Get(string mac) =>
        Known.TryGetValue(mac, out var e) ? (e.Name, e.How, e.Model, e.Kind, e.Given) : default;

    /// <summary>The name you give a device; an empty one takes it back.</summary>
    public static void Give(string mac, string? name)
    {
        var given = Clean(name);
        Known.AddOrUpdate(mac, _ => new Entry(null, null, DateTime.MinValue, Given: given), (_, e) => e with { Given = given });
        Save();
    }

    /// <summary>Asks the devices that are here now and not asked lately, in the background. True if any is being asked.
    /// While you look at the page, the ones without a name are asked again sooner.</summary>
    public static bool Refresh(IEnumerable<(string Mac, string Ip)> online, bool watched = false)
    {
        foreach (var (mac, ip) in online)
        {
            if (Known.TryGetValue(mac, out var e) && e.Form == Form &&
                DateTime.UtcNow - e.At < (e.Name != null ? Again : watched ? AgainWatched : AgainNoName))
                continue;
            if (Queued.TryAdd(mac, 0))
                Queue.Enqueue((mac, ip));
        }
        if (Queue.IsEmpty)
            return busy == 1;
        if (Interlocked.Exchange(ref busy, 1) == 0)
            _ = Task.Run(Work);
        return true;
    }

    /// <summary>For a new device: asks now, waiting a few seconds, and remembers the answer.</summary>
    public static string? Now(string mac, string ip)
    {
        Learn(new[] { (mac, ip) });
        Save();
        return Get(mac).Name;
    }

    /// <summary>Messiah.Core.exe device-names: the devices on the networks you are on now, each asked for its name.</summary>
    public static int List()
    {
        var nets = Networks.Current();
        Presence.AskEverybody(nets).Wait();
        foreach (var net in nets)
        {
            Console.WriteLine(net.Name);
            var here = Presence.Keys.Where(k => k.StartsWith(net.Name + "|")).Select(k => (Mac: k[(net.Name.Length + 1)..], Presence.Get(k)!.Ip)).ToList();
            Learn(here);
            foreach (var (mac, ip) in here)
            {
                var (name, how, model, kind, _) = Get(mac);
                Console.WriteLine($"  {ip,-16} {mac,-18} {how ?? "-",-8} {name ?? "-",-24} {kind ?? "-",-9} {model ?? "-",-20} {Oui.Maker(mac) ?? ""}".TrimEnd());
            }
        }
        return 0;
    }

    private static void Work()
    {
        try
        {
            while (!Queue.IsEmpty)
            {
                var batch = new List<(string Mac, string Ip)>();
                while (batch.Count < 64 && Queue.TryDequeue(out var d))
                    batch.Add(d);
                try { Learn(batch); }
                finally
                {
                    foreach (var d in batch)
                        Queued.TryRemove(d.Mac, out _);
                }
            }
        }
        catch { }
        finally
        {
            busy = 0;
            Save();
        }
    }

    private static void Learn(IReadOnlyCollection<(string Mac, string Ip)> devices)
    {
        var asked = devices.Where(d => IPAddress.TryParse(d.Ip, out var a) && a.AddressFamily == AddressFamily.InterNetwork && Rules.IsLocalAddress(d.Ip)).ToList();
        if (asked.Count == 0)
            return;
        var said = Ask(asked.Select(d => d.Ip).Distinct().ToList());
        foreach (var (mac, ip) in asked)
            Remember(mac, said[ip]);
    }

    private static void Remember(string mac, Said s)
    {
        var name = Clean(s.Friendly) ?? Clean(s.Host);
        var model = Models(Clean(s.Model));
        var kind = KindOf($"{name} {model} {s.Model}", s.Offers, s.How, Oui.Maker(mac));
        Known.AddOrUpdate(mac,
            _ => new Entry(name, name == null ? null : s.How, DateTime.UtcNow, model, kind, Form: Form),
            // A device that did not answer this time keeps what it said before, and is asked again within the hour.
            (_, old) => new Entry(name ?? old.Name, name == null ? old.How : s.How,
                name == null && old.Name != null ? DateTime.UtcNow - Again + AgainNoName : DateTime.UtcNow,
                model ?? Models(old.Model), kind ?? old.Kind, old.Given, Form));
    }

    private static void Save()
    {
        try { store?.SetState("deviceNames", JsonSerializer.Serialize(Known.ToDictionary(k => k.Key, k => k.Value))); }
        catch { }
    }

    /// <summary>A name fit to show: printable, short, without ".local" or a trailing dot, and not just an address.</summary>
    internal static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\uFFFD'))
            return null;
        name = name.Trim().TrimEnd('.');
        foreach (var end in new[] { ".local", ".lan", ".home", ".localdomain" })
            if (name.EndsWith(end, StringComparison.OrdinalIgnoreCase))
                name = name[..^end.Length];
        // Marks that hide or turn text around could make one device look like another.
        name = new string(name.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
        name = Regex.Replace(name, @"(?<=\w)[-_][0-9A-Fa-f]{16,}$", ""); // a serial number after the name
        if (name.Length == 0 || IPAddress.TryParse(name, out _) || name.Contains("in-addr.arpa", StringComparison.OrdinalIgnoreCase))
            return null;
        return name.Length > 63 ? name[..63] : name;
    }

    internal static string? Models(string? model) => model switch
    {
        null => null,
        _ when Regex.IsMatch(model, @"^[A-Z]\d{2,4}[a-z]?AP$") => null, // the number of a circuit board: tells people nothing
        "Mac16,10" or "Mac16,11" => "Mac mini (2024)",
        _ when model.StartsWith("AppleTV") => "Apple TV",
        _ when model.StartsWith("AudioAccessory") => "HomePod",
        _ => model,
    };

    private static readonly (string Kind, Regex Rx)[] Kinds = new (string, string)[]
    {
        ("watch", @"\bwatch"), ("phone", @"iphone|\bphone\b|pixel|\bSM-[AFGMNS]\d|\bgalaxy (s|a|z|note)"), ("tablet", @"ipad|tablet|\bSM-[TX]\d|galaxy tab"),
        ("console", @"playstation|\bPS[345]\b|xbox|nintendo"), ("vacuum", @"irobot|roomba|roborock|vacuum"),
        ("speaker", @"homepod|sonos|\becho\b|soundbar|speaker"), ("printer", @"printer|laserjet|officejet|deskjet|pixma|ecotank"),
        ("tv", @"\btv\b|appletv|bravia|\bKD-\d|\bXR-\d|\b[UQ]E\d\d|chromecast|television"),
        ("computer", @"macbook|\bimac|\bmac\b|mac-?mini|\bmac\d|^desktop-|^laptop-|\bPC\b"),
    }.Select(k => (k.Item1, new Regex(k.Item2, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))).ToArray();

    /// <summary>What sort of device it looks like, or null. A guess from its own words, only for recognising it.</summary>
    internal static string? KindOf(string words, ISet<string> offers, string? how, string? maker)
    {
        foreach (var (kind, rx) in Kinds)
            if (rx.IsMatch(words))
                return kind;
        if (offers.Contains("_androidtvremote2._tcp"))
            return "tv";
        if (offers.Contains("_ipp._tcp") || offers.Contains("_printer._tcp"))
            return "printer";
        if (maker?.Contains("iRobot", StringComparison.OrdinalIgnoreCase) == true)
            return "vacuum";
        return how == "netbios" ? "computer" : null;
    }

    // --- The questions ------------------------------------------------------------------------------------------

    private static readonly string[] Services =
    {
        "_airplay._tcp", "_companion-link._tcp", "_googlecast._tcp", "_androidtvremote2._tcp", "_hap._tcp", "_ipp._tcp", "_printer._tcp", "_raop._tcp",
    };
    private static readonly IPEndPoint MdnsAll = new(IPAddress.Parse("224.0.0.251"), 5353), UpnpAll = new(IPAddress.Parse("239.255.255.250"), 1900);

    private static Dictionary<string, Said> Ask(IReadOnlyCollection<string> ips)
    {
        var said = ips.ToDictionary(ip => ip, _ => new Said());
        // A computer can be on two networks at once: each is asked through its own card.
        Parallel.ForEach(ips.GroupBy(From).Where(g => g.Key != null), group => Listen(group.Key!, group.ToList(), said));
        Parallel.ForEach(said, new ParallelOptions { MaxDegreeOfParallelism = 8 }, kv =>
        {
            var (ip, s) = kv;
            foreach (var page in s.Pages.Take(4))
                Describe(s, Fetch(page));
            if (Clean(s.Friendly) != null || Clean(s.Host) != null)
                return;
            if (Clean(NetBios(IPAddress.Parse(ip))) is { } n)
                (s.Host, s.How) = (n, "netbios");
            else if (Clean(ReverseDns(ip)) is { } d)
                (s.Host, s.How) = (d, "dns");
        });
        return said;
    }

    /// <summary>This computer's own address on the network where that device is.</summary>
    private static IPAddress? From(string ip)
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(ip, 9); // sends nothing, only picks the way
            return ((IPEndPoint)s.LocalEndPoint!).Address;
        }
        catch { return null; }
    }

    private static void Listen(IPAddress me, List<string> ips, Dictionary<string, Said> said)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(me, 0));
            udp.Client.ReceiveTimeout = 250;
            try { udp.Client.IOControl(unchecked((int)0x9800000C), new byte[4], null); } catch { } // a device with a closed port must not end the listening
            var search = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: upnp:rootdevice\r\n\r\n");
            var start = Environment.TickCount64;
            var round = 0;
            while (Environment.TickCount64 - start < 5000)
            {
                if (round < 3 && Environment.TickCount64 - start >= round * 1300)
                {
                    round++;
                    var services = Question(Services.Select(x => x + ".local"));
                    Send(udp, services, MdnsAll);
                    Send(udp, search, UpnpAll);
                    foreach (var ip in ips)
                    {
                        var b = IPAddress.Parse(ip).GetAddressBytes();
                        var who = Question(new[] { $"{b[3]}.{b[2]}.{b[1]}.{b[0]}.in-addr.arpa" });
                        Send(udp, who, new IPEndPoint(new IPAddress(b), 5353));
                        Send(udp, who, MdnsAll); // some answer only what is asked of everyone
                        Send(udp, services, new IPEndPoint(new IPAddress(b), 5353));
                        Send(udp, search, new IPEndPoint(new IPAddress(b), 1900));
                    }
                }
                try
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    var reply = udp.Receive(ref from);
                    // Only what the device says about itself.
                    if (!said.TryGetValue(from.Address.ToString(), out var s) || !ips.Contains(from.Address.ToString()))
                        continue;
                    if (reply.Length > 5 && reply[0] == 'H' && reply[1] == 'T')
                        Page(s, Encoding.Latin1.GetString(reply), from.Address);
                    else
                        Mdns(s, reply, from.Address);
                }
                catch (SocketException) { }
            }
        }
        catch { }
    }

    private static void Send(UdpClient udp, byte[] data, IPEndPoint to)
    {
        try { udp.Send(data, data.Length, to); }
        catch (SocketException) { }
    }

    /// <summary>An mDNS question for the PTR records of these names, to be answered straight back to us.</summary>
    private static byte[] Question(IEnumerable<string> names)
    {
        var q = new List<byte> { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        foreach (var name in names)
        {
            foreach (var label in name.Split('.'))
            {
                q.Add((byte)label.Length);
                q.AddRange(Encoding.ASCII.GetBytes(label));
            }
            q.AddRange(new byte[] { 0, 0, 12, 0x80, 1 });
            q[5]++;
        }
        return q.ToArray();
    }

    /// <summary>Takes a name and a model out of one mDNS answer.</summary>
    internal static void Mdns(Said s, byte[] m, IPAddress from)
    {
        try
        {
            if (m.Length < 12)
                return;
            var b = from.GetAddressBytes();
            var self = $"{b[3]}.{b[2]}.{b[1]}.{b[0]}.in-addr.arpa";
            int questions = m[4] << 8 | m[5], answers = (m[6] << 8 | m[7]) + (m[8] << 8 | m[9]) + (m[10] << 8 | m[11]);
            var at = 12;
            for (var i = 0; i < questions; i++)
            {
                ReadName(m, ref at);
                at += 4;
            }
            for (var i = 0; i < answers && at + 10 <= m.Length; i++)
            {
                var owner = ReadName(m, ref at);
                var type = m[at] << 8 | m[at + 1];
                var length = m[at + 8] << 8 | m[at + 9];
                at += 10;
                if (type == 12)
                {
                    var p = at;
                    var target = ReadName(m, ref p);
                    if (owner.Equals(self, StringComparison.OrdinalIgnoreCase))
                        (s.Host, s.How) = (target, "mdns");
                    else if (Services.FirstOrDefault(x => owner.Equals(x + ".local", StringComparison.OrdinalIgnoreCase)) is { } service)
                    {
                        s.Offers.Add(service);
                        // These use the name people see; the others add numbers to it.
                        if (service is "_airplay._tcp" or "_companion-link._tcp" or "_androidtvremote2._tcp" && target.Length > owner.Length + 1 &&
                            Clean(target[..^(owner.Length + 1)]) is { } friendly)
                            (s.Friendly, s.How) = (s.Friendly ?? friendly, "mdns");
                    }
                }
                else if (type == 16)
                    for (var p = at; p < at + length && p + 1 + m[p] <= m.Length; p += 1 + m[p])
                    {
                        var kv = Encoding.UTF8.GetString(m, p + 1, m[p]).Split('=', 2);
                        if (kv.Length < 2 || kv[1].Length < 2)
                            continue;
                        if (kv[0] is "model" or "am" or "ty")
                            s.Model = kv[1];
                        else if (kv[0] == "md" && !kv[1].Contains(',')) // for sound services "md" is a list of numbers
                            s.Model ??= kv[1];
                        else if (kv[0] == "fn")
                            (s.Friendly, s.How) = (kv[1], "mdns");
                    }
                at += length;
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidDataException) { }
    }

    // --- UPnP: the address of a short description, kept by the device itself ------------------------------------

    /// <summary>Only a page on the very device that answered: it must not send us anywhere else.</summary>
    internal static void Page(Said s, string reply, IPAddress from)
    {
        var line = reply.Split('\n').FirstOrDefault(l => l.StartsWith("location:", StringComparison.OrdinalIgnoreCase));
        if (line != null && s.Pages.Count < 8 && Uri.TryCreate(line[9..].Trim(), UriKind.Absolute, out var url) &&
            url.Scheme == "http" && url.Host == from.ToString())
            s.Pages.Add(url.AbsoluteUri);
    }

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 128 * 1024 };

    private static string Fetch(string url)
    {
        try { return Http.GetStringAsync(url).GetAwaiter().GetResult(); }
        catch { return ""; }
    }

    // Read as plain text on purpose: the guard does not run an XML reader on what a stranger's device sends.
    internal static void Describe(Said s, string page)
    {
        string? Field(string tag)
        {
            var i = page.IndexOf($"<{tag}>", StringComparison.OrdinalIgnoreCase);
            var j = i < 0 ? -1 : page.IndexOf('<', i + tag.Length + 2);
            return j < 0 ? null : Clean(WebUtility.HtmlDecode(page[(i + tag.Length + 2)..j]));
        }
        if (Field("modelName") is { } model && model is not ("MediaRenderer" or "MediaServer"))
            s.Model ??= model;
        // Routers call themselves things like "UPNP IGD": no name to recognise anything by.
        if (s.Friendly == null && s.Host == null && Field("friendlyName") is { } name && !name.Contains("IGD", StringComparison.OrdinalIgnoreCase))
            (s.Friendly, s.How) = (name, "upnp");
    }

    private static string ReadName(byte[] m, ref int at)
    {
        var labels = new List<string>();
        var jumped = false;
        var p = at;
        for (var hops = 0; hops < 64; hops++)
        {
            int len = m[p];
            if (len == 0)
            {
                if (!jumped)
                    at = p + 1;
                return string.Join('.', labels);
            }
            if ((len & 0xC0) == 0xC0)
            {
                if (!jumped)
                    at = p + 2;
                jumped = true;
                p = (len & 0x3F) << 8 | m[p + 1];
                continue;
            }
            labels.Add(Encoding.UTF8.GetString(m, p + 1, len));
            p += len + 1;
        }
        throw new InvalidDataException("name loop");
    }

    // --- NetBIOS: "what are your names?" to port 137 ------------------------------------------------------------

    private static string? NetBios(IPAddress ip)
    {
        var q = new List<byte> { 0x4D, 0x53, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20 };
        // The name "*" padded with zeros, in NetBIOS' half-byte encoding.
        var name = new byte[16];
        name[0] = (byte)'*';
        foreach (var c in name)
        {
            q.Add((byte)('A' + (c >> 4)));
            q.Add((byte)('A' + (c & 0x0F)));
        }
        q.AddRange(new byte[] { 0, 0, 0x21, 0, 1 }); // NBSTAT, class IN
        var r = Exchange(q.ToArray(), new IPEndPoint(ip, 137));
        try
        {
            // Header (12) + the question name (34) + type, class, TTL, length (10) = 56; then the number of names.
            if (r == null || r.Length < 57)
                return null;
            var count = r[56];
            for (var i = 0; i < count && 57 + i * 18 + 18 <= r.Length; i++)
            {
                var at = 57 + i * 18;
                var suffix = r[at + 15];
                var group = (r[at + 16] & 0x80) != 0;
                if (suffix == 0 && !group)
                    return Encoding.ASCII.GetString(r, at, 15).Trim();
            }
        }
        catch { }
        return null;
    }

    private static string? ReverseDns(string ip)
    {
        try
        {
            var lookup = Dns.GetHostEntryAsync(ip);
            return lookup.Wait(TimeSpan.FromSeconds(2)) ? lookup.Result.HostName : null;
        }
        catch { return null; }
    }

    private static byte[]? Exchange(byte[] query, IPEndPoint to)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.ReceiveTimeout = 1200;
            udp.Send(query, query.Length, to);
            var until = DateTime.UtcNow.AddMilliseconds(1200);
            while (DateTime.UtcNow < until)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                var reply = udp.Receive(ref from);
                if (from.Address.Equals(to.Address))
                    return reply; // only what the device itself says
            }
        }
        catch { }
        return null;
    }
}
