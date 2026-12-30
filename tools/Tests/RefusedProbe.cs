using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using Messiah.Core;

/// <summary>
/// Can connections the firewall refused be seen cheaply? Windows' filtering engine tells about each one, without
/// turning on any log or audit. For 60 seconds this only counts what comes, by address, and what it costs. Needs an administrator:
///   dotnet run --project tools\Tests -- --live-scan
/// </summary>
internal static class RefusedProbe
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void OnEvent(IntPtr context, IntPtr netEvent);

    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription { public IntPtr Template; public uint Flags; public Guid Session; }

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)]
    private static extern uint FwpmEngineOpen0(string? server, uint authn, IntPtr identity, IntPtr session, out IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineClose0(IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmNetEventSubscribe0(IntPtr engine, ref Subscription subscription, OnEvent callback, IntPtr context, out IntPtr handle);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmNetEventUnsubscribe0(IntPtr engine, IntPtr handle);

    public static int Run()
    {
        var gate = new object();
        var seen = new Dictionary<string, (int Times, HashSet<int> Ports)>();
        int total = 0, broken = 0;
        OnEvent callback = (_, e) =>
        {
            try
            {
                // FWPM_NET_EVENT_HEADER: time 8, what is known 4, IP version 4, protocol 4, local 16, remote 16, local port 2, remote port 2.
                var known = Marshal.ReadInt32(e, 8);
                const int addressesAndPorts = 0x2 | 0x4 | 0x8 | 0x100;
                if ((known & addressesAndPorts) != addressesAndPorts)
                    return;
                string from;
                if (Marshal.ReadInt32(e, 12) == 0)
                    from = new IPAddress(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(Marshal.ReadInt32(e, 36)))).ToString();
                else
                {
                    var b = new byte[16];
                    Marshal.Copy(e + 36, b, 0, 16);
                    from = new IPAddress(b).ToString();
                }
                lock (gate)
                {
                    total++;
                    if (!seen.TryGetValue(from, out var s) && seen.Count < 1000)
                        s = (0, new HashSet<int>());
                    if (s.Ports == null)
                        return;
                    s.Ports.Add((ushort)Marshal.ReadInt16(e, 52));
                    seen[from] = (s.Times + 1, s.Ports);
                }
            }
            catch { broken++; }
        };
        var error = FwpmEngineOpen0(null, 10, IntPtr.Zero, IntPtr.Zero, out var engine);
        if (error != 0)
        {
            Console.WriteLine($"Could not open the filtering engine: 0x{error:X}. Run this from PowerShell opened as administrator.");
            return 2;
        }
        try
        {
            var what = new Subscription();
            error = FwpmNetEventSubscribe0(engine, ref what, callback, IntPtr.Zero, out var handle);
            if (error != 0)
            {
                Console.WriteLine(error == 5 ? "Run this from PowerShell opened as administrator." : $"Windows does not give these events: 0x{error:X}");
                return 1;
            }
            foreach (var net in Networks.Current())
            {
                using var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
                s.Connect(net.Gateway, 9);
                Console.WriteLine($"On your phone (same Wi-Fi) open:  http://{((IPEndPoint)s.LocalEndPoint!).Address}:8099   It will not open: that is right.");
            }
            Console.WriteLine("Counting for 60 seconds...");
            var cpu = Process.GetCurrentProcess().TotalProcessorTime;
            // A device that tries to connect asks for our address first, so it shows up here even if Windows says nothing of it.
            var before = Native.Neighbours().Select(n => n.Ip).ToHashSet();
            var came = new HashSet<string>();
            for (var left = 60; left > 0; left -= 5)
            {
                Console.WriteLine($"{left} s left. Open or refresh the page on the phone now.");
                Thread.Sleep(5000);
                foreach (var n in Native.Neighbours().Where(n => !before.Contains(n.Ip) && Rules.IsLocalAddress(n.Ip)))
                    came.Add(n.Ip);
            }
            cpu = Process.GetCurrentProcess().TotalProcessorTime - cpu;
            FwpmNetEventUnsubscribe0(engine, handle);
            lock (gate)
            {
                Console.WriteLine($"Refused: {total} · unreadable: {broken} · processor time: {cpu.TotalMilliseconds:0} ms");
                foreach (var (from, s) in seen.OrderByDescending(x => x.Value.Ports.Count).Take(15))
                    Console.WriteLine($"  {(Rules.IsLocalAddress(from) ? "home    " : "internet")} {from}  {s.Times} times, {s.Ports.Count} ports: {string.Join(", ", s.Ports.Order().Take(8))}");
                Console.WriteLine("Came to this computer during the count: " + (came.Count == 0 ? "nobody new" : string.Join(", ", came)));
                Console.WriteLine(seen.Any(x => x.Value.Ports.Contains(8099)) ? "The phone was seen." : "Nothing came to port 8099.");
            }
        }
        finally { FwpmEngineClose0(engine); }
        GC.KeepAlive(callback);
        return 0;
    }
}
