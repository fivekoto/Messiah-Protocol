using System.Net;
using System.Net.NetworkInformation;

namespace Messiah.Core;

/// <summary>
/// Your internet provider: the owner of the first public address on the way out. Found with a packet that is only
/// allowed a few steps, so it runs out inside the provider's network and reaches nobody. Looked at once a day.
/// Large sites keep copies of their videos and updates at the providers, which is why its name shows up in lists.
/// </summary>
internal static class Provider
{
    private const int Steps = 4;
    private static long at = long.MinValue;
    private static int busy;
    private static volatile Owners.Owner? now;

    public static Owners.Owner? Now => now;
    internal static void Set(Owners.Owner? owner) => now = owner; // for the tests

    public static void Tick(Config config)
    {
        if (!config.AddressLists || !Owners.Ready || at != long.MinValue && Environment.TickCount64 - at < (now == null ? 3_600_000 : 86_400_000) || Interlocked.Exchange(ref busy, 1) == 1)
            return;
        at = Environment.TickCount64;
        _ = Task.Run(async () =>
        {
            try { now = await Find() ?? now; }
            catch (Exception e) when (e is PingException or InvalidOperationException or NetworkInformationException) { } // no network now
            finally { Volatile.Write(ref busy, 0); }
        });
    }

    private static async Task<Owners.Owner?> Find()
    {
        using var ping = new Ping();
        for (var steps = 1; steps <= Steps; steps++)
        {
            var reply = await ping.SendPingAsync(IPAddress.Parse("1.1.1.1"), 1500, new byte[8], new PingOptions(steps, true));
            if (reply.Status == IPStatus.Success)
                return null; // it arrived: that is not the provider
            if (reply.Status == IPStatus.TtlExpired && reply.Address is { } a && !Traffic.IsHome(a) && Owners.Of(a) is { } owner)
                return owner;
        }
        return null;
    }
}
