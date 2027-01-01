using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Messiah.Core;

/// <summary>
/// How much memory Windows can still give out (its memory and the page file together). When that ends, programs crash and
/// the screen can go dark for a moment. Messiah says it while there is still a little left, and names who holds the most.
/// </summary>
internal sealed class Memory
{
    public readonly record struct State(long Free, long Limit);

    private const long Gb = 1L << 30;
    private int looks;
    private bool told;

    /// <summary>Close to the end: under a twentieth of everything, at least 1 and at most 4 GB.</summary>
    internal static bool IsLow(State s) => s.Limit > 0 && s.Free < Math.Clamp(s.Limit / 20, Gb, 4 * Gb);

    /// <summary>True once when memory is running out: on the second look in a row, and again only after it was well.</summary>
    internal bool Look(State s)
    {
        if (!IsLow(s))
        {
            looks = 0;
            if (s.Free > s.Limit / 7)
                told = false;
            return false;
        }
        if (++looks < 2 || told)
            return false;
        return told = true;
    }

    /// <summary>Only for the trial without memory: there a limit holds one process, and Windows' answer is about the whole computer.</summary>
    internal static Func<State>? Instead;

    public static State Now()
    {
        if (Instead is { } other)
            return other();
        var m = new Status { Length = (uint)Marshal.SizeOf<Status>() };
        return GlobalMemoryStatusEx(ref m) ? new((long)m.AvailPageFile, (long)m.TotalPageFile) : default;
    }

    public static bool LowNow => IsLow(Now());

    /// <summary>So little that even a small look would be cut short.</summary>
    public static bool NoneNow => Now() is { Limit: > 0, Free: < 300L << 20 };

    /// <summary>Who holds the most, all running copies of a program together.</summary>
    internal static List<(string Name, int Copies, long Bytes)> Largest(Func<int, string> imageOf, int count)
    {
        var all = new List<(string Name, long Bytes)>();
        foreach (var p in Process.GetProcesses())
            using (p)
                try { all.Add((imageOf(p.Id) is { Length: > 0 } image ? image : p.ProcessName + ".exe", p.PagedMemorySize64)); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // it has just ended
        return all.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.Count(), g.Sum(x => x.Bytes)))
            .OrderByDescending(x => x.Item3).Take(count).ToList();
    }

    internal static Signal Signal(State s, IEnumerable<(string Name, int Copies, long Bytes)> largest)
    {
        static string G(long bytes) => (bytes / (double)Gb).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var lines = largest.Select(x => "\n• " + (x.Name.Contains('\\') ? Labels.Of(x.Name) : x.Name) + (x.Copies > 1 ? " ×" + x.Copies : "") + $" – {G(x.Bytes)} GB").ToList();
        return new Signal
        {
            Kind = "memory", Severity = Severity.Yellow, Learnable = false,
            Title = T("Паметта на компютъра свършва"),
            What = T($"Остават {G(s.Free)} от {G(s.Limit)} GB.") + (lines.Count > 0 ? T("\n\nНай-много държат:") + string.Concat(lines) : ""),
            Why = T("Когато паметта свърши, програмите се сриват и незапазеното се губи. Екранът също може да изгасне за малко."),
            Todo = T("Запази си работата и затвори програмата от списъка, която не ти трябва сега."),
            Key = "memory|" + DateTime.Now.ToString("O"),
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref Status status);
}
