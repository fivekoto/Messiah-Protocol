using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// Which devices are on the network now. Windows knows only the ones this computer talked to lately, and a sleeping
/// phone misses the first question, so Messiah asks: every few minutes the devices it knows, and every address of the
/// network, several times, when you open the Devices page. The question is one empty packet; only a device that
/// answered just now counts as seen.
/// </summary>
internal static class Presence
{
    internal sealed record Seen(string Ip, DateTime At);

    internal static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan AskKnown = TimeSpan.FromMinutes(3), AskAll = TimeSpan.FromMinutes(2);
    private const string Memory = "lanSeen";
    private const int Rounds = 8, Most = 500;

    // Key: network name|card address.
    private static readonly ConcurrentDictionary<string, Seen> Devices = new();
    private static Store? store;
    private static long askedAt = -1, savedAt, sweptAt = -1;
    private static int again, sweeping;
    private static volatile bool dirty;

    public static void Load(Store s)
    {
        store = s;
        Devices.Clear();
        try
        {
            foreach (var (key, seen) in JsonSerializer.Deserialize<Dictionary<string, Seen>>(s.GetState(Memory) ?? "{}") ?? new())
                Devices[key] = seen;
        }
        catch (JsonException) { }
    }

    public static bool Looking => sweeping == 1;
    public static IEnumerable<string> Keys => Devices.Keys;
    public static Seen? Get(string key) => Devices.GetValueOrDefault(key);
    public static bool Here(string key, DateTime now) => Devices.TryGetValue(key, out var s) && now - s.At < Fresh;

    internal static void Note(string key, string ip, DateTime now)
    {
        Devices[key] = new Seen(ip, now);
        dirty = true;
    }

    /// <summary>Every few seconds, from the watcher of the network.</summary>
    public static void Tick(IReadOnlyCollection<Networks.Net> nets)
    {
        if (store == null)
            return;
        Look(nets);
        var now = Environment.TickCount64;
        if (askedAt < 0 || now - askedAt > AskKnown.TotalMilliseconds)
        {
            askedAt = now;
            again = 3; // a sleeping phone hears the second or the third
        }
        if (again > 0)
        {
            again--;
            foreach (var net in nets)
                Ask(net, Devices.Where(d => d.Key.StartsWith(net.Name + "|") && DateTime.Now - d.Value.At > TimeSpan.FromMinutes(1)).Select(d => d.Value.Ip).Distinct());
        }
        if (dirty && now - savedAt > 60_000)
        {
            savedAt = now;
            Save();
        }
    }

    internal static void Save()
    {
        dirty = false;
        foreach (var old in Devices.OrderByDescending(d => d.Value.At).Skip(Most).Select(d => d.Key).ToList())
            Devices.TryRemove(old, out _);
        store?.SetState(Memory, JsonSerializer.Serialize(Devices.ToDictionary(d => d.Key, d => d.Value)));
    }

    /// <summary>Asks the whole network in the background, unless it was just asked. For the Devices page.</summary>
    public static void Sweep()
    {
        if (store == null || (sweptAt >= 0 && Environment.TickCount64 - sweptAt < AskAll.TotalMilliseconds) || Interlocked.Exchange(ref sweeping, 1) == 1)
            return;
        sweptAt = Environment.TickCount64;
        _ = Task.Run(async () =>
        {
            try { await AskEverybody(Networks.Current()); }
            catch { }
            finally { sweeping = 0; }
        });
    }

    /// <summary>About twenty seconds.</summary>
    internal static async Task AskEverybody(IReadOnlyCollection<Networks.Net> nets)
    {
        var began = DateTime.Now;
        var all = nets.ToDictionary(n => n, n => Own(n) is { } own ? Hosts(own.Ip, own.Prefix) : new());
        for (var round = 0; round < Rounds; round++)
        {
            var answered = Devices.Values.Where(d => d.At >= began).Select(d => d.Ip).ToHashSet();
            foreach (var (net, hosts) in all)
                Ask(net, hosts.Where(h => !answered.Contains(h)));
            await Task.Delay(2500);
            Look(nets);
        }
        Save();
    }

    private static void Look(IReadOnlyCollection<Networks.Net> nets)
    {
        var now = DateTime.Now;
        foreach (var (index, ip, mac) in Native.Reachable())
            if (nets.FirstOrDefault(n => n.Index == index) is { } net && ip != net.Gateway && Rules.IsLocalAddress(ip))
                Note($"{net.Name}|{mac}", ip, now);
    }

    /// <summary>One empty packet to a port nothing listens on: before it can go, Windows must find the device.</summary>
    private static void Ask(Networks.Net net, IEnumerable<string> ips)
    {
        try
        {
            if (Own(net) is not { } own)
                return;
            using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
            udp.Bind(new IPEndPoint(own.Ip, 0));
            var hosts = Hosts(own.Ip, own.Prefix).ToHashSet(); // never past this network
            var sent = 0;
            foreach (var ip in ips.Where(hosts.Contains))
            {
                try { udp.SendTo(Array.Empty<byte>(), new IPEndPoint(IPAddress.Parse(ip), 9)); }
                catch (SocketException) { }
                if (++sent % 32 == 0)
                    Thread.Sleep(10);
            }
        }
        catch (SocketException) { }
    }

    private static (IPAddress Ip, int Prefix)? Own(Networks.Net net)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            try
            {
                var p = nic.GetIPProperties();
                if (nic.OperationalStatus == OperationalStatus.Up && p.GetIPv4Properties()?.Index == net.Index &&
                    p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork) is { } own)
                    return (own.Address, own.PrefixLength);
            }
            catch (NetworkInformationException) { }
        return null;
    }

    /// <summary>The other addresses of this network; of a big one, only the 254 around this computer.</summary>
    internal static List<string> Hosts(IPAddress own, int prefix)
    {
        var bits = 32 - Math.Clamp(prefix, 24, 32);
        var b = own.GetAddressBytes();
        var me = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        var size = 1u << bits;
        var first = me & ~(size - 1);
        var list = new List<string>();
        for (var i = 1u; i + 1 < size; i++)
            if (first + i != me)
                list.Add($"{(first + i) >> 24}.{(first + i) >> 16 & 255}.{(first + i) >> 8 & 255}.{(first + i) & 255}");
        return list;
    }
}
