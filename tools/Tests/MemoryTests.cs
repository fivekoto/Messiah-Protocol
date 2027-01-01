using System.Diagnostics;
using System.Runtime.InteropServices;
using Messiah.Core;

/// <summary>What the guard does when memory ends: for real, in a child process that Windows gives only a little.</summary>
internal static class MemoryTests
{
    public static void Run(Action<string, bool> check)
    {
        const long gb = 1L << 30;
        var m = new Memory();
        check("memory: enough is not low, a little is", !Memory.IsLow(new(10 * gb, 52 * gb)) && Memory.IsLow(new(2 * gb, 52 * gb)) && Memory.IsLow(new(gb / 2, 8 * gb)) && !Memory.IsLow(new(5 * gb, 256 * gb)) && !Memory.IsLow(default));
        check("memory: one short moment is not told", !m.Look(new(gb, 52 * gb)) && !m.Look(new(20 * gb, 52 * gb)) && !m.Look(new(gb, 52 * gb)));
        check("memory: told once while it lasts", m.Look(new(gb, 52 * gb)) && !m.Look(new(gb, 52 * gb)) && !m.Look(new(4 * gb, 52 * gb)) && !m.Look(new(gb, 52 * gb)) && !m.Look(new(gb, 52 * gb)));
        m.Look(new(20 * gb, 52 * gb));
        check("memory: and again after it was well", !m.Look(new(gb, 52 * gb)) && m.Look(new(gb, 52 * gb)));
        check("memory: Windows answers", Memory.Now() is { Limit: > gb, Free: > 0 });

        var largest = Memory.Largest(_ => "", 5);
        check("memory: the largest programs, in order", largest.Count == 5 && largest[0].Bytes >= largest[4].Bytes && largest[4].Bytes > 0);
        Console.WriteLine("      now: " + Messiah.Lang.Pick(Memory.Signal(Memory.Now(), largest).What, "bg").Replace("\n", " "));
        var said = Messiah.Lang.Pick(Memory.Signal(new(3 * gb / 2, 52 * gb), [("game.exe", 3, 8 * gb), ("paint.exe", 1, gb)]).What, "en");
        check("memory: the signal names them", said.Contains("1.5 of 52.0 GB") && said.Contains("• game.exe ×3 – 8.0 GB") && said.Contains("• paint.exe – 1.0 GB"));

        var beat = new DateTime(2027, 1, 10, 12, 0, 0);
        check("memory: a stop while it was full is not called an attack", CoreService.StoppedByMemory(beat.AddMinutes(-1).ToString("O"), beat, false) && CoreService.StoppedByMemory(null, beat, true));
        check("memory: any other stop still is", !CoreService.StoppedByMemory(null, beat, false) && !CoreService.StoppedByMemory(beat.AddMinutes(-30).ToString("O"), beat, false));

        // Errors do not get out, and are said once.
        var notes = new List<string>();
        check("steady: an error stays inside and is said once", !Steady.Try("t1", () => throw new OutOfMemoryException(), notes.Add) && !Steady.Try("t1", () => throw new OutOfMemoryException(), notes.Add) && notes.Count == 1 && Steady.Try("t1", () => { }, notes.Add));
        check("steady: also when it cannot be written", !Steady.Try("t2", () => throw new OutOfMemoryException(), _ => throw new OutOfMemoryException()));
        using (var stop = new CancellationTokenSource())
        {
            var times = 0;
            var t = Steady.Start("t3", () => Steady.Loop("t3", TimeSpan.FromMilliseconds(5), () => { if (++times == 5) stop.Cancel(); throw new InvalidOperationException(); }, stop.Token, null), stop.Token, null);
            check("steady: goes on after errors, until told to stop", t!.Join(5000) && times == 5);
        }

        if (Memory.Now().Free < 4 * gb)
        {
            check("the trial without memory: this computer has too little free now, NOT tried", false);
            return;
        }
        // .NET itself can still end at a place nobody can catch, about once in thirty tries: then once more, and it is said.
        var (code, got) = Trial();
        if (code != 0)
        {
            Console.WriteLine($"-     memory: the first try ended with {code}: {got}");
            (code, got) = Trial();
        }
        check($"memory ended for real and the guard's threads went on (exit {code}: {got})", code == 0 && got.Contains("went on"));
    }

    private static (int Code, string Said) Trial()
    {
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--no-memory") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        var read = child.StandardOutput.ReadToEndAsync();
        _ = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(60_000))
            child.Kill();
        child.WaitForExit();
        return (child.ExitCode, read.GetAwaiter().GetResult().Trim());
    }

    /// <summary>--no-memory: a hard limit from Windows on this process alone, memory filled to the last byte, then freed.</summary>
    public static int Child()
    {
        Steady.HoldStack();
        using var stop = new CancellationTokenSource();
        int good = 0, bad = 0;
        // What failed on 1 January 2027: asking Windows for all programs, and a new thread, on a thread of its own.
        void Work()
        {
            try
            {
                using (var p = Process.GetCurrentProcess()) _ = p.Threads.Count;
                foreach (var p in Process.GetProcesses()) p.Dispose();
                Steady.NeedRoom(); // as the guard does before each thread of its own
                var t = new Thread(() => { });
                t.Start();
                t.Join();
                _ = new byte[4 << 20].Length;
                Interlocked.Increment(ref good);
            }
            catch { Interlocked.Increment(ref bad); throw; }
        }
        // And what cannot wait: Windows goes on telling of events.
        var events = 0;
        var names = new Dictionary<int, string>();
        void Event()
        {
            lock (names)
            {
                if (names.Count > 500) names.Clear();
                names[events % 700] = "C:\\folder\\file" + events;
            }
            Interlocked.Increment(ref events);
        }
        var say = (string s) => { _ = s.Length; };
        var threads = Enumerable.Range(0, 3).Select(i => Steady.Start("w" + i, () => Steady.Loop("w" + i, TimeSpan.FromMilliseconds(30), Work, stop.Token, say), stop.Token, say)!).ToList();
        threads.Add(Steady.Start("events", () => { while (!stop.IsCancellationRequested) { Steady.Try("event", Event, say); Thread.Sleep(1); } }, stop.Token, say)!);
        Thread.Sleep(500);
        var before = Volatile.Read(ref good);

        using var self = Process.GetCurrentProcess();
        var limit = new Limits { Flags = 0x100, ProcessMemory = (nuint)(self.PagedMemorySize64 + (900L << 20)) };
        var job = CreateJobObject(0, null);
        if (!SetInformationJobObject(job, 9, ref limit, Marshal.SizeOf<Limits>()) || !AssignProcessToJobObject(job, self.Handle))
        {
            Console.WriteLine("no limit: " + Marshal.GetLastWin32Error());
            return 3;
        }
        var most = (long)limit.ProcessMemory;
        Memory.Instead = () => { var c = new Counters { Size = (uint)Marshal.SizeOf<Counters>() }; K32GetProcessMemoryInfo(-1, ref c, c.Size); return new(most - (long)c.Pagefile, most); };
        _ = Memory.NoneNow;
        var held = new nint[20_000];
        var n = 0;
        foreach (var size in new[] { 1 << 20, 1 << 16 })
            while (n < held.Length && VirtualAlloc(0, (nuint)size, 0x3000, 4) is var at and not 0)
                held[n++] = at;
        Thread.Sleep(1000);
        var (resting, seen) = (Volatile.Read(ref good) + Volatile.Read(ref bad), Volatile.Read(ref events));
        var none = Memory.NoneNow;
        Thread.Sleep(2000);
        var rested = none && resting == Volatile.Read(ref good) + Volatile.Read(ref bad) && Volatile.Read(ref events) > seen;
        for (var i = 0; i < n; i++)
            VirtualFree(held[i], 0, 0x8000);
        var then = Volatile.Read(ref good);
        Thread.Sleep(1500);
        var after = Volatile.Read(ref good);
        stop.Cancel();
        var ok = before > 0 && rested && after > then && threads.All(t => t.Join(3000));
        Console.WriteLine($"{(ok ? "went on" : "NOT")}: {before} rounds before, {bad} failed, rested {rested}, {events - seen} events, {after - then} after");
        return ok ? 0 : 4;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinSet, MaxSet;
        public uint Active;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Counters
    {
        public uint Size, Faults;
        public nuint PeakSet, Set, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile;
    }

    [DllImport("kernel32.dll")] private static extern bool K32GetProcessMemoryInfo(nint process, ref Counters counters, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateJobObject(nint security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint VirtualAlloc(nint at, nuint size, uint how, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFree(nint at, nuint size, uint how);
}
