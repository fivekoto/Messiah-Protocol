using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Messiah;
using Messiah.Core;

/// <summary>
/// Does the guard see, with Windows' own events, a program that follows the keyboard or reads what was copied? Windows tells
/// which program asks, never which key or what text. Takes a minute. Needs an administrator:
///   dotnet run --project tools\Tests -- --live-keys [file for the result]
/// It makes three harmless tries of its own and throws away what they return, to prove that such a thing is seen.
/// </summary>
internal static class KeysProbe
{
    private const int Seconds = 40;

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

    public static int Run(string? file, string temp)
    {
        if (!Paths.IsElevated())
        {
            Console.WriteLine("Run this from PowerShell opened as administrator.");
            return 2;
        }
        // The guard's own code, with its records in a temporary folder.
        var config = new Config { LearningDays = 0 };
        var store = new Store(Path.Combine(temp, "keys-probe.db"));
        var bus = new SignalBus(store, () => config);
        using var etw = new EtwMonitor(bus, store, new Guard(() => config), () => config);
        var peeks = new Peeks(store, bus, etw, () => config);
        int events = 0, asked = 0;
        using var listener = new DnsListener("Messiah-KeysProbe");
        listener.Peeked = (id, from, value, at) =>
        {
            Interlocked.Increment(ref events);
            if (id == 1003 && Convert.ToInt32(value("PID")) == Environment.ProcessId)
                Interlocked.Increment(ref asked);
            peeks.Heard(id, from, value, at);
        };
        Console.CancelKeyPress += (_, _) => listener.Stop();
        var listening = Task.Run(listener.Run);
        Thread.Sleep(2000);

        Console.WriteLine("Own harmless tries...");
        var tries = Try();
        var me = Process.GetCurrentProcess();
        me.Refresh();
        var cpu = me.TotalProcessorTime;
        Console.WriteLine("Write a few words in another window now, until this says stop.");
        for (var until = Environment.TickCount64 + 20_000; Environment.TickCount64 < until; Thread.Sleep(10))
            _ = GetAsyncKeyState(0x10);
        Console.WriteLine($"Stop. {Seconds} seconds more: copy and paste something unimportant.");
        for (var left = Seconds; left > 0; left -= 5)
        {
            Thread.Sleep(5000);
            peeks.Save();
        }
        me.Refresh();
        cpu = me.TotalProcessorTime - cpu;
        listener.Stop();
        listening.Wait(5000);

        var rows = JsonSerializer.SerializeToNode(peeks.View(Array.Empty<string>()))!.AsArray();
        bool Mine(string what) => rows.Any(r => (string)r!["Image"]! == Environment.ProcessPath && r["Items"]!.AsArray().Any(i => (string)i!["What"]! == what));
        var text = new StringBuilder();
        text.AppendLine($"{(Mine("keys") ? "seen    " : "NOT SEEN")}  own try: following the keyboard ({(tries.Keyboard ? "done" : "Windows refused it")})");
        text.AppendLine($"{(asked > 0 ? "seen    " : "NOT SEEN")}  own try: asking which key is down, while you write ({asked} events)");
        text.AppendLine($"{(Mine("copied") ? "seen    " : "NOT SEEN")}  own try: reading what was copied ({(tries.Copied ? "done" : "nothing was copied as text")})");
        text.AppendLine($"{(store.Signals(0, 0, 50, 1, true).Any(s => (string)s["kind"]! == "peek" && (string)s["image"]! == Environment.ProcessPath) ? "ok      " : "MISSING ")}  a yellow signal for this unsigned program");
        text.AppendLine($"{events} events in {Seconds + 20} s, processor time {cpu.TotalMilliseconds:0} ms with the own tries");
        foreach (var r in rows)
            text.AppendLine($"  {r!["Image"]}: {string.Join(", ", r["Items"]!.AsArray().Select(i => $"{i!["What"]} x{i["Times"]}"))}");
        Console.Write(text);
        if (file != null)
            File.WriteAllText(file, text.ToString());
        store.Dispose();
        return 0;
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
