using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// The name a device on the local network gives itself, so the Devices page says "Living-room-TV" and not only the
/// maker of its network card. Asked in this order, each with a short wait, only on the local network:
///   1. mDNS: the device itself, for the name of its own address (phones, Macs, printers, TVs answer this);
///   2. NetBIOS: the device itself, for its computer name (Windows computers, network drives);
///   3. DNS: the router, if it keeps names for the addresses it hands out.
/// A device can call itself anything, so this is a name to recognise it by, not proof of what it is.
/// Asked once a day at most per device, one device at a time, and remembered (state "deviceNames").
/// </summary>
internal static class DeviceNames
{
    private sealed record Entry(string? Name, string? How, DateTime At);

    private static readonly ConcurrentDictionary<string, Entry> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<(string Mac, string Ip)> Queue = new();
    private static readonly ConcurrentDictionary<string, byte> Queued = new(StringComparer.OrdinalIgnoreCase);
    private static Store? store;
    private static int busy;
    private static readonly TimeSpan Again = TimeSpan.FromHours(24);
    private static readonly TimeSpan AgainNoName = TimeSpan.FromHours(1);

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

    /// <summary>The remembered name, and how it was learned (mdns, netbios, dns).</summary>
    public static (string? Name, string? How) Get(string mac) =>
        Known.TryGetValue(mac, out var e) ? (e.Name, e.How) : (null, null);

    /// <summary>Asks the devices that are here now and not asked lately, in the background. True if any is being asked.</summary>
    public static bool Refresh(IEnumerable<(string Mac, string Ip)> online)
    {
        foreach (var (mac, ip) in online)
        {
            if (Known.TryGetValue(mac, out var e) && DateTime.UtcNow - e.At < (e.Name == null ? AgainNoName : Again))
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

    /// <summary>For a new device: asks now, waiting at most a few seconds, and remembers the answer.</summary>
    public static string? Now(string mac, string ip)
    {
        var (name, how) = Ask(ip);
        Remember(mac, name, how);
        return name;
    }

    /// <summary>Messiah.Core.exe device-names: the devices on the networks you are on now, each asked for its name.</summary>
    public static int List()
    {
        var neighbours = Native.Neighbours();
        foreach (var net in Networks.Current())
        {
            Console.WriteLine(net.Name);
            foreach (var n in neighbours.Where(n => n.Index == net.Index && Rules.IsLocalAddress(n.Ip)))
            {
                var (name, how) = Ask(n.Ip);
                Console.WriteLine($"  {n.Ip,-16} {n.Mac,-18} {how ?? "-",-8} {name ?? "-",-24} {Oui.Maker(n.Mac) ?? ""}".TrimEnd());
            }
        }
        return 0;
    }

    private static void Work()
    {
        try
        {
            while (Queue.TryDequeue(out var d))
            {
                var (name, how) = Ask(d.Ip);
                Remember(d.Mac, name, how);
                Queued.TryRemove(d.Mac, out _);
            }
        }
        finally
        {
            busy = 0;
            Save();
        }
    }

    private static void Remember(string mac, string? name, string? how)
    {
        // A device that did not answer this time keeps the name it gave before.
        if (name == null && Known.TryGetValue(mac, out var old) && old.Name != null)
            Known[mac] = old with { At = DateTime.UtcNow - Again + AgainNoName };
        else
            Known[mac] = new Entry(name, how, DateTime.UtcNow);
    }

    private static void Save()
    {
        try { store?.SetState("deviceNames", JsonSerializer.Serialize(Known.ToDictionary(k => k.Key, k => k.Value))); }
        catch { }
    }

    private static (string? Name, string? How) Ask(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork || !Rules.IsLocalAddress(ip))
            return (null, null);
        if (Clean(Mdns(address)) is { } m)
            return (m, "mdns");
        if (Clean(NetBios(address)) is { } n)
            return (n, "netbios");
        if (Clean(ReverseDns(ip)) is { } d)
            return (d, "dns");
        return (null, null);
    }

    /// <summary>A name fit to show: printable, short, without ".local" or a trailing dot, and not just an address.</summary>
    private static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        name = name.Trim().TrimEnd('.');
        foreach (var end in new[] { ".local", ".lan", ".home", ".localdomain" })
            if (name.EndsWith(end, StringComparison.OrdinalIgnoreCase))
                name = name[..^end.Length];
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0 || IPAddress.TryParse(name, out _) || name.Contains("in-addr.arpa", StringComparison.OrdinalIgnoreCase))
            return null;
        return name.Length > 63 ? name[..63] : name;
    }

    // --- mDNS: "who is 192.168.1.8?" sent to the device's own port 5353, answer straight back to us ---------------

    private static string? Mdns(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        var q = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in new[] { b[3].ToString(), b[2].ToString(), b[1].ToString(), b[0].ToString(), "in-addr", "arpa" })
        {
            q.Add((byte)label.Length);
            q.AddRange(Encoding.ASCII.GetBytes(label));
        }
        q.AddRange(new byte[] { 0, 0, 12, 0x80, 1 }); // PTR, class IN, answer by unicast
        // Some devices answer only a question sent to the mDNS group; the answer still comes from the device itself.
        var reply = Exchange(q.ToArray(), new IPEndPoint(ip, 5353), new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
        return reply == null ? null : FirstPtr(reply);
    }

    /// <summary>The first PTR answer in a DNS message.</summary>
    private static string? FirstPtr(byte[] m)
    {
        try
        {
            if (m.Length < 12)
                return null;
            int questions = m[4] << 8 | m[5], answers = (m[6] << 8 | m[7]) + (m[8] << 8 | m[9]) + (m[10] << 8 | m[11]);
            var at = 12;
            for (var i = 0; i < questions; i++)
            {
                ReadName(m, ref at);
                at += 4;
            }
            for (var i = 0; i < answers && at + 10 <= m.Length; i++)
            {
                ReadName(m, ref at);
                var type = m[at] << 8 | m[at + 1];
                var length = m[at + 8] << 8 | m[at + 9];
                at += 10;
                if (type == 12)
                {
                    var p = at;
                    return ReadName(m, ref p);
                }
                at += length;
            }
        }
        catch { }
        return null;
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

    private static byte[]? Exchange(byte[] query, IPEndPoint to, IPEndPoint? also = null)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.ReceiveTimeout = 1200;
            udp.Send(query, query.Length, to);
            if (also != null)
                udp.Send(query, query.Length, also);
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
