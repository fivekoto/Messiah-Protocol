using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Messiah.Core;

/// <summary>
/// Names for addresses, so you see "github.com (140.82.112.3:443)" and not only numbers.
///
/// First choice: the name a program asked Windows for just before it connected, taken from Windows' own DNS
/// client events. That is where the program meant to go. When there was no such question (a browser with its own
/// "secure DNS", a cached answer from before Messiah started), Messiah asks the address's reverse name and keeps it
/// only if that name leads back to the same address, because whoever owns an address can write any reverse name.
/// </summary>
internal static class Names
{
    private const int Max = 20_000;
    private static readonly ConcurrentDictionary<string, (string Name, DateTime At)> known = new();
    private static readonly ConcurrentDictionary<string, DateTime> asked = new();
    // Addresses whose name only leads to a tracker: a site can give one a name of its own (metrics.shop.example).
    private static readonly ConcurrentDictionary<string, bool> disguised = new();
    // Names a browser asked for: they are the sites you visit, so they are never written next to another program.
    private static readonly ConcurrentDictionary<string, bool> browsed = new();
    private static readonly SemaphoreSlim lookups = new(2);

    /// <summary>From a DNS answer: this address belongs to that name.</summary>
    public static void Remember(string ip, string name, bool leadsToTracker = false, bool byBrowser = false)
    {
        name = name.Trim().TrimEnd('.').ToLowerInvariant();
        if (name.Length == 0 || name.Length > 253)
            return;
        known[ip] = (name, DateTime.UtcNow);
        if (byBrowser)
            browsed[ip] = true;
        else
            browsed.TryRemove(ip, out _);
        if (leadsToTracker)
            disguised[ip] = true;
        else
            disguised.TryRemove(ip, out _);
        if (known.Count > Max)
            Prune();
    }

    private static void Prune()
    {
        foreach (var old in known.OrderBy(kv => kv.Value.At).Take(Max / 4).Select(kv => kv.Key).ToList())
        {
            known.TryRemove(old, out _);
            disguised.TryRemove(old, out _);
            browsed.TryRemove(old, out _);
        }
    }

    public const string Hidden = "*";

    /// <summary>
    /// The tracker behind this address, if its name says so. Nothing is looked up. One that hides behind the name of
    /// a site you opened in a browser is only counted: its name would say which site it was.
    /// </summary>
    public static string? Tracker(string ip) =>
        !known.TryGetValue(ip, out var k) ? null : Owners.IsTracker(k.Name) ? k.Name :
        !disguised.ContainsKey(ip) ? null : browsed.ContainsKey(ip) ? Hidden : k.Name;

    /// <summary>The name of an address if a program asked for it. Nothing is looked up.</summary>
    public static string? Known(string ip) => known.TryGetValue(ip, out var k) ? k.Name : null;

    /// <summary>
    /// The site behind an address ("api.github.com" → "github.com"), unless only a browser asked for it.
    /// </summary>
    public static string? Site(string ip)
    {
        if (browsed.ContainsKey(ip) || Known(ip) is not { } name)
            return null;
        var parts = name.Split('.');
        if (parts.Length < 2 || name.EndsWith(".arpa") || name.EndsWith(".local") || parts[^1].All(char.IsDigit))
            return null;
        var keep = parts.Length > 2 && parts[^1].Length == 2 && parts[^2].Length <= 3 ? 3 : 2; // example.co.uk
        return string.Join('.', parts[^keep..]);
    }

    /// <summary>The name of an address, if known. An unknown public address is looked up in the background.</summary>
    public static string? Of(string ip)
    {
        if (known.TryGetValue(ip, out var k))
            return k.Name;
        if (!Rules.IsLocalAddress(ip) && IPAddress.TryParse(ip, out var addr))
            LookUp(ip, addr);
        return null;
    }

    /// <summary>"ip:port" (as Messiah keeps it) shown with its name: "github.com (140.82.112.3:443)".</summary>
    public static string Label(string where)
    {
        var colon = where.LastIndexOf(':');
        var ip = colon > 0 ? where[..colon] : where;
        return Of(ip) is { } name ? $"{name} ({where})" : where;
    }

    /// <summary>The reverse name, kept only if it resolves back to the same address. At most two at a time, once an hour per address.</summary>
    private static void LookUp(string ip, IPAddress addr)
    {
        var now = DateTime.UtcNow;
        if (asked.TryGetValue(ip, out var at) && now - at < TimeSpan.FromHours(1))
            return;
        asked[ip] = now;
        if (asked.Count > Max)
            foreach (var old in asked.Where(kv => now - kv.Value > TimeSpan.FromHours(1)).Select(kv => kv.Key).ToList())
                asked.TryRemove(old, out _);
        _ = Task.Run(async () =>
        {
            if (!await lookups.WaitAsync(0))
            {
                asked.TryRemove(ip, out _); // busy: try again next time it is needed
                return;
            }
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var entry = await Dns.GetHostEntryAsync(ip, cts.Token);
                var name = entry.HostName;
                if (string.IsNullOrEmpty(name) || name == ip)
                    return;
                var back = await Dns.GetHostAddressesAsync(name, cts.Token);
                if (back.Any(b => b.Equals(addr) || (b.IsIPv4MappedToIPv6 && b.MapToIPv4().Equals(addr))))
                    known.TryAdd(ip, (name.TrimEnd('.').ToLowerInvariant(), DateTime.UtcNow));
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException) { }
            finally
            {
                lookups.Release();
            }
        });
    }
}

/// <summary>Listens to Windows' DNS client (a light, separate ETW session) and feeds Names.</summary>
internal sealed class DnsListener(string sessionName = "Messiah-Dns") : IDisposable
{
    private static readonly Guid DnsClient = new("1C95126E-7EEA-49A9-A3FE-A378B03DDB4D"); // Microsoft-Windows-DNS-Client
    private const int QueryCompleted = 3008;
    private static readonly Guid Wmi = new("1418EF04-B0B4-4623-BF7E-D74AB47BBDAA"); // Microsoft-Windows-WMI-Activity
    private const int WmiAsked = 11;
    private static readonly Guid Win32k = new("8c416c79-d49b-4f01-a467-e56d3aa8234c"); // Microsoft-Windows-Win32k
    // Only who asks for keys (0x400), who copies and who reads what was copied. The provider has no keys or texts in these.
    private const ulong Peeking = 0x400 | 0x40000000000 | 0x80000000000;
    /// <summary>Who follows the keyboard or reads what was copied: the event, the process, its values, when.</summary>
    public Action<int, int, Func<string, object?>, DateTime>? Peeked;
    /// <summary>A program asked Windows about the computer: its process and the question.</summary>
    public Action<int, string>? Asked;
    public Func<int, bool> IsBrowser = _ => false;
    private TraceEventSession? session;
    public long Answers;

    /// <summary>Blocks until Stop. Runs on its own thread.</summary>
    public void Run()
    {
        session = new TraceEventSession(sessionName) { StopOnDispose = true };
        session.EnableProvider(DnsClient, TraceEventLevel.Informational);
        // The names matter more: without the questions the listener still runs.
        try { session.EnableProvider(Wmi, TraceEventLevel.Informational, options: new TraceEventProviderOptions { EventIDsToEnable = new[] { WmiAsked } }); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        if (Peeked != null)
            try { session.EnableProvider(Win32k, TraceEventLevel.Informational, Peeking, new TraceEventProviderOptions { EventIDsToEnable = new[] { 459, 460, 463, 1001, 1002, 1003 } }); }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        var parser = new RegisteredTraceEventParser(session.Source);
        parser.All += OnEvent;
        session.Source.Process();
    }

    private void OnEvent(TraceEvent e)
    {
        try
        {
            if (e.ProviderGuid == Win32k)
            {
                Peeked?.Invoke((int)e.ID, e.ProcessID, e.PayloadByName, e.TimeStamp);
                return;
            }
            if (e.ProviderGuid == Wmi)
            {
                if ((int)e.ID == WmiAsked && e.PayloadByName("Operation") is string operation && e.PayloadByName("ClientProcessId") is { } pid)
                    Asked?.Invoke(Convert.ToInt32(pid), operation);
                return;
            }
            if ((int)e.ID != QueryCompleted)
                return;
            if (e.PayloadByName("QueryStatus") is { } status && Convert.ToInt64(status) != 0)
                return;
            if (e.PayloadByName("QueryName") is not string name || e.PayloadByName("QueryResults") is not string results)
                return;
            // "type:  5 cname.example.net;::ffff:1.2.3.4;2606:50c0::153;" — addresses, sometimes an alias first.
            var parts = results.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var tracker = parts.Any(p => p.StartsWith("type:", StringComparison.Ordinal) && Owners.IsTracker(p[(p.LastIndexOf(' ') + 1)..]));
            var byBrowser = IsBrowser(e.ProcessID);
            foreach (var part in parts)
            {
                var text = part.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) ? part[7..] : part;
                if (IPAddress.TryParse(text, out var ip))
                {
                    Names.Remember(ip.ToString(), name, tracker, byBrowser);
                    Interlocked.Increment(ref Answers);
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { }
    }

    public void Stop()
    {
        try { session?.Stop(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        session?.Dispose();
    }
}
