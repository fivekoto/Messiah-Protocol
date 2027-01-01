using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Messiah.Core;

/// <summary>
/// Makes whoever opens a bait file wait a moment. The guard holds the file the way the Windows file server does for
/// its clients: Windows keeps the next one who opens it waiting until the guard lets go. By then it has decided, and a
/// program it stops has read nothing. Never longer than a few seconds, and not at all when the guard is not running.
/// </summary>
internal sealed class Baits : IDisposable
{
    private sealed class Held
    {
        public required SafeFileHandle File;
        public required ManualResetEvent Opened;
        public GCHandle Pin;
        public RegisteredWaitHandle? Wait;
        public readonly ManualResetEventSlim Decided = new();
    }

    /// <summary>Windows tells the guard about an opened file up to a second later.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromSeconds(3);
    private readonly Dictionary<string, Held> held = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> let = new(StringComparer.OrdinalIgnoreCase);
    private bool gone;

    /// <summary>Holds these files and lets go of the others. Cheap to call again and again.</summary>
    public void Hold(IEnumerable<string> paths)
    {
        var want = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (held)
        {
            foreach (var old in held.Keys.Where(k => !want.Contains(k)).ToList())
                LetGo(old);
            foreach (var path in want)
                if (!gone && !held.ContainsKey(path) && Environment.TickCount64 - let.GetValueOrDefault(path, -5000) >= 5000)
                    Take(path);
        }
    }

    /// <summary>The guard has seen who opened it, and has stopped it if it had to.</summary>
    public void Decided(string path)
    {
        lock (held)
            if (held.TryGetValue(path, out var h))
                h.Decided.Set();
    }

    private void Take(string path)
    {
        const uint read = 0x80000000, everyone = 7, existing = 3, overlapped = 0x40000000, batchOplock = 0x90008;
        var file = CreateFile(path, read, everyone, 0, existing, overlapped, 0);
        if (file.IsInvalid)
        {
            file.Dispose();
            return;
        }
        var opened = new ManualResetEvent(false);
        var h = new Held { File = file, Opened = opened };
        h.Pin = GCHandle.Alloc(new NativeOverlapped { EventHandle = opened.SafeWaitHandle.DangerousGetHandle() }, GCHandleType.Pinned);
        // Refused while someone has the file open: tried again at the next round.
        if (DeviceIoControl(file, batchOplock, 0, 0, 0, 0, out _, h.Pin.AddrOfPinnedObject()) || Marshal.GetLastWin32Error() != 997)
        {
            Free(h);
            return;
        }
        held[path] = h;
        h.Wait = ThreadPool.RegisterWaitForSingleObject(opened, (_, _) =>
        {
            h.Decided.Wait(Longest);
            lock (held)
                if (held.TryGetValue(path, out var now) && now == h)
                    LetGo(path);
        }, null, -1, executeOnlyOnce: true);
    }

    private void LetGo(string path)
    {
        if (!held.Remove(path, out var h))
            return;
        let[path] = Environment.TickCount64;
        h.Wait?.Unregister(null);
        Free(h);
    }

    private static void Free(Held h)
    {
        h.Decided.Set();
        h.File.Dispose(); // closing ends the request, and whoever waits goes on
        h.Opened.WaitOne(1000); // Windows still writes to the pinned memory until the request has ended
        h.Pin.Free();
        h.Opened.Dispose();
    }

    public void Dispose()
    {
        lock (held)
        {
            gone = true;
            foreach (var path in held.Keys.ToList())
                LetGo(path);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint how, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, nint input, int inputSize, nint output, int outputSize, out int returned, nint overlapped);
}
