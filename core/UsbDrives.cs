using System.Runtime.InteropServices;
using System.Text;

namespace Messiah.Core;

/// <summary>Which drive letters are USB disks or memory cards (a big external disk calls itself "fixed", so the bus is asked).</summary>
internal static class UsbDrives
{
    private static volatile bool[] usb = new bool[26];
    private static uint seen;
    private static long lookedAt;
    private static Dictionary<string, string> devices = new(StringComparer.OrdinalIgnoreCase);
    private static long devicesAt;

    /// <summary>For the tests: this letter counts as a USB disk.</summary>
    internal static void Pretend(char letter, bool on)
    {
        var next = (bool[])usb.Clone();
        next[char.ToUpperInvariant(letter) - 'A'] = on;
        usb = next;
    }

    public static bool Holds(string path) =>
        path.Length > 2 && path[1] == ':' && char.IsAsciiLetter(path[0]) && usb[char.ToUpperInvariant(path[0]) - 'A'];

    /// <summary>Asks again when a drive came or went, and once a minute.</summary>
    public static void Refresh()
    {
        var mask = GetLogicalDrives();
        if (mask == seen && Environment.TickCount64 - lookedAt < 60_000)
            return;
        seen = mask;
        lookedAt = Environment.TickCount64;
        var next = new bool[26];
        for (var i = 0; i < 26; i++)
            next[i] = (mask & (1u << i)) != 0 && OnUsb((char)('A' + i));
        usb = next;
    }

    /// <summary>A disk plugged in after the watching began can come as \Device\HarddiskVolume9\... instead of E:\...</summary>
    public static string Letters(string path)
    {
        if (!path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            return path;
        var end = path.IndexOf('\\', 8);
        if (end < 0)
            return path;
        var device = path[..end];
        if (!devices.TryGetValue(device, out var letter) && Environment.TickCount64 - devicesAt > 5000)
        {
            devicesAt = Environment.TickCount64;
            var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var name = new StringBuilder(260);
            for (var c = 'A'; c <= 'Z'; c++)
                if (QueryDosDevice(c + ":", name, name.Capacity) > 0)
                    next[name.ToString()] = c + ":";
            devices = next;
            devices.TryGetValue(device, out letter);
        }
        return letter == null ? path : letter + path[end..];
    }

    /// <summary>The same disk has the same number in any port and under any letter.</summary>
    public static string Id(char letter) =>
        GetVolumeInformation(letter + @":\", null, 0, out var serial, out _, out _, null, 0) ? serial.ToString("X8") : letter.ToString();

    private static bool OnUsb(char letter)
    {
        const uint queryProperty = 0x2D1400;
        // No access is asked for, so nothing is read from the disk and it is not woken up.
        var h = CreateFile($@"\\.\{letter}:", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == new IntPtr(-1))
            return false;
        try
        {
            var answer = new byte[1024];
            return DeviceIoControl(h, queryProperty, new byte[12], 12, answer, answer.Length, out var got, IntPtr.Zero) && got >= 32 &&
                   BitConverter.ToInt32(answer, 28) is 4 or 7 or 12 or 13; // FireWire, USB, SD, MMC
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll")] private static extern uint GetLogicalDrives();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint QueryDosDevice(string name, StringBuilder target, int max);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(IntPtr h, uint code, byte[] ask, int askSize, byte[] answer, int answerSize, out int got, IntPtr overlapped);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeInformation(string root, StringBuilder? name, int nameSize, out uint serial, out uint max, out uint flags, StringBuilder? fs, int fsSize);
}
