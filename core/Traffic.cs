using System.Net;
using System.Net.Sockets;

namespace Messiah.Core;

/// <summary>
/// How much each program sent and received, by day, the internet apart from the network at home. Only amounts:
/// no addresses and no content. Counted in memory and written every few minutes.
/// </summary>
internal sealed class Traffic
{
    public const int KeepMonths = 13;
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(5);

    private sealed class Flow
    {
        public string Image = "";
        public long Sent, Received, HomeSent, HomeReceived;
    }

    private readonly Dictionary<string, Flow> flows = new();
    private readonly object gate = new();
    private DateTime day = DateTime.Today, savedAt = DateTime.UtcNow;

    /// <summary>Versions of a program are one program; its path is worked out once per process.</summary>
    public void Add(Proc p, long bytes, bool sent, bool home)
    {
        if (!ReferenceEquals(p.TrafficImage, p.Image))
        {
            p.TrafficImage = p.Image;
            p.TrafficKey = Rules.Stable(p.Image);
        }
        lock (gate)
        {
            if (!flows.TryGetValue(p.TrafficKey, out var f))
                flows[p.TrafficKey] = f = new Flow();
            f.Image = p.Image;
            if (home && sent) f.HomeSent += bytes;
            else if (home) f.HomeReceived += bytes;
            else if (sent) f.Sent += bytes;
            else f.Received += bytes;
        }
    }

    public void Save(Store store, bool now = false, DateTime? today = null)
    {
        lock (gate)
        {
            var date = (today ?? DateTime.Now).Date;
            if (!now && date == day && DateTime.UtcNow - savedAt < SaveEvery)
                return;
            // What was counted until now belongs to the day it was counted in.
            store.AddTraffic(day, flows.Select(f => (f.Key, f.Value.Image, f.Value.Sent, f.Value.Received, f.Value.HomeSent, f.Value.HomeReceived)));
            flows.Clear();
            day = date;
            savedAt = DateTime.UtcNow;
        }
    }

    /// <summary>The network at home; the same answer as Rules.IsLocalAddress, without making text of every packet's address.</summary>
    public static bool IsHome(IPAddress addr)
    {
        Span<byte> b = stackalloc byte[16];
        if (!addr.TryWriteBytes(b, out var n))
            return false;
        if (n == 16 && addr.IsIPv4MappedToIPv6)
        {
            b[12..].CopyTo(b);
            n = 4;
        }
        if (n == 4)
            return b[0] is 10 or 127 or (>= 224 and <= 239) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 172 && b[1] is >= 16 and <= 31) || b[..4].IndexOfAnyExcept((byte)255) < 0 || b[..4].IndexOfAnyExcept((byte)0) < 0;
        return b[0] is 0xff or 0xfc or 0xfd || (b[0] == 0xfe && b[1] == 0x80) || addr.Equals(IPAddress.IPv6Loopback) || addr.Equals(IPAddress.IPv6Any);
    }

    /// <summary>A program talking to another on this same computer: nothing goes over any network.</summary>
    public static bool IsThisComputer(IPAddress addr) =>
        IPAddress.IsLoopback(addr) || (addr.AddressFamily == AddressFamily.InterNetworkV6 && addr.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(addr.MapToIPv4()));

    public static bool IsThisComputer(string addr) =>
        addr.StartsWith("127.") || addr == "::1" || addr.StartsWith("::ffff:127.", StringComparison.OrdinalIgnoreCase);

    /// <summary>For the window: the programs over a period, and the whole (or one program) by day; a year goes by month.</summary>
    public object View(Store store, int days, string? program)
    {
        Save(store, now: true);
        var today = DateTime.Today;
        var from = days switch
        {
            <= 1 => today,
            <= 31 => today.AddDays(1 - days),
            _ => new DateTime(today.Year, today.Month, 1).AddMonths(-11),
        };
        var programs = store.TrafficPrograms(from);
        foreach (var p in programs)
            p["name"] = p["image"] is string { Length: > 0 } image ? Path.GetFileName(image) : T("непозната програма");
        return new { First = store.TrafficFirst(), From = from.ToString("yyyy-MM-dd"), Months = days > 31, Days = store.TrafficDays(from, days > 31, program), Programs = programs };
    }
}
