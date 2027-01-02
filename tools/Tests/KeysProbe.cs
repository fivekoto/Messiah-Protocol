using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Messiah.Core;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

/// <summary>
/// Can a program that follows the keyboard or reads what was copied be seen, and what does it cost? Windows tells which
/// program asks, never which key or what text. For a minute this only counts who asks. Needs an administrator:
///   dotnet run --project tools\Tests -- --live-keys [file for the result]
/// It makes three harmless tries of its own and throws away what they return, to prove that such a thing is seen.
/// </summary>
internal static class KeysProbe
{
    private static readonly Guid Provider = new("8c416c79-d49b-4f01-a467-e56d3aa8234c");
    private const ulong Asked = 0x400, ReadsCopied = 0x80000000000;
    private const int Seconds = 60;

    [StructLayout(LayoutKind.Sequential)]
    private struct Device { public ushort Page, Usage; public uint Flags; public IntPtr Window; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(Device[] devices, int count, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint ex, string type, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr more);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);

    public static int Run(string? file)
    {
        if (!Paths.IsElevated())
        {
            Console.WriteLine("Run this from PowerShell opened as administrator.");
            return 2;
        }
        var seen = new ConcurrentDictionary<(int Pid, string What), int>();
        var names = new ConcurrentDictionary<int, string>();
        int events = 0, broken = 0;
        void Note(int pid, string what)
        {
            seen.AddOrUpdate((pid, what), 1, (_, n) => n + 1);
            names.GetOrAdd(pid, Name); // at once: it may be gone by the end
        }

        using var session = new TraceEventSession("Messiah-KeysProbe") { StopOnDispose = true };
        Console.CancelKeyPress += (_, _) => session.Dispose();
        session.Source.Dynamic.All += e =>
        {
            if (e.ProviderGuid != Provider)
                return;
            Interlocked.Increment(ref events);
            try
            {
                switch ((int)e.ID)
                {
                    case 463:
                        int reader = Number(e, "CallerPid"), owner = Number(e, "OwnerPid");
                        Note(reader, reader == owner ? "reads what it copied itself" : "reads what another program copied");
                        break;
                    case 1001 when Number(e, "UsagePage") == 1 && Number(e, "Usage") == 6:
                        var flags = Number(e, "Flags");
                        Note(Number(e, "ProcessId"), (flags & 1) != 0 ? "stopped following the keyboard" : (flags & 0x1100) != 0 ? "follows the keyboard, also in the background" : "follows the keyboard in its own window");
                        break;
                    case 1002 when Number(e, "FilterType") is 2 or 13:
                        Note(e.ProcessID, "a hook on the keyboard");
                        break;
                    case 1003:
                        Note(Number(e, "PID"), "asks again and again which key is down, in the background");
                        break;
                }
            }
            catch { Interlocked.Increment(ref broken); }
        };
        session.EnableProvider(Provider, TraceEventLevel.Informational, Asked | ReadsCopied);
        var listening = Task.Run(() => session.Source.Process());
        Thread.Sleep(1500);

        Console.WriteLine("Own harmless tries...");
        var tries = Try();
        Thread.Sleep(3000);
        Console.WriteLine($"Listening for {Seconds} seconds. Meanwhile: copy and paste something unimportant, and write a few words anywhere.");
        var me = Process.GetCurrentProcess();
        me.Refresh();
        var cpu = me.TotalProcessorTime;
        var from = Volatile.Read(ref events);
        for (var left = Seconds; left > 0; left -= 10)
        {
            Console.WriteLine($"{left} s left");
            Thread.Sleep(10_000);
        }
        me.Refresh();
        cpu = me.TotalProcessorTime - cpu;
        var came = Volatile.Read(ref events) - from;
        var lost = session.EventsLost;
        session.Flush();
        Thread.Sleep(1500);
        session.Stop();
        listening.Wait(5000);

        var text = new StringBuilder();
        bool Mine(string what) => seen.ContainsKey((Environment.ProcessId, what));
        text.AppendLine($"{(Mine("follows the keyboard, also in the background") ? "seen    " : "NOT SEEN")}  own try: following the keyboard ({(tries.Keyboard ? "done" : "Windows refused it")})");
        text.AppendLine($"{(Mine("asks again and again which key is down, in the background") ? "seen    " : "NOT SEEN")}  own try: asking which key is down");
        text.AppendLine($"{(Mine("reads what another program copied") || Mine("reads what it copied itself") ? "seen    " : "NOT SEEN")}  own try: reading what was copied ({(tries.Copied ? "done" : "nothing was copied as text")})");
        text.AppendLine($"{came} events in {Seconds} s · lost {lost} · unreadable {broken} · processor time {cpu.TotalMilliseconds:0} ms ({cpu.TotalSeconds / Seconds / Environment.ProcessorCount:P3} of the computer)");
        foreach (var ((pid, what), times) in seen.Where(x => x.Key.Pid != Environment.ProcessId).OrderBy(x => names[x.Key.Pid]).ThenByDescending(x => x.Value))
            text.AppendLine($"  {names[pid]} ({pid}): {what} ×{times}");
        Console.Write(text);
        if (file != null)
            File.WriteAllText(file, text.ToString());
        return 0;
    }

    private static int Number(TraceEvent e, string name) => unchecked((int)Convert.ToInt64(e.PayloadByName(name)));

    private static string Name(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            try { return p.MainModule?.FileName ?? p.ProcessName; }
            catch { return p.ProcessName; }
        }
        catch { return "(already closed)"; }
    }

    /// <summary>What they return is never looked at: only Shift is asked about, and the copied text is not opened.</summary>
    private static (bool Keyboard, bool Copied) Try()
    {
        var window = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        var size = Marshal.SizeOf<Device>();
        var keyboard = RegisterRawInputDevices(new[] { new Device { Page = 1, Usage = 6, Flags = 0x100, Window = window } }, 1, size);
        RegisterRawInputDevices(new[] { new Device { Page = 1, Usage = 6, Flags = 1 } }, 1, size);
        var copied = false;
        if (OpenClipboard(window))
        {
            copied = GetClipboardData(13) != IntPtr.Zero;
            CloseClipboard();
        }
        for (var until = Environment.TickCount64 + 4000; Environment.TickCount64 < until; Thread.Sleep(10))
            _ = GetAsyncKeyState(0x10);
        DestroyWindow(window);
        return (keyboard, copied);
    }
}
