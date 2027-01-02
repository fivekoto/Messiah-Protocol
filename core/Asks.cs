using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// Which programs ask Windows for the numbers that tell this computer from every other: the serial number of the
/// disk, of the computer, of the processor. Honest programs ask too (licences, updates), so it is a list to look at
/// and never a signal. Only questions through WMI are seen; a program can also ask the disk itself.
/// </summary>
internal sealed class Asks
{
    public const int KeepDays = 31;
    // The question can be heard before the start of the program that asked it.
    private const int WaitMs = 3000, MaxWaiting = 10_000;

    private readonly ConcurrentQueue<(int Pid, string What, long At)> waiting = new();
    private readonly Dictionary<(string Program, string What), (string Image, long Times)> counts = new();
    private readonly object gate = new();
    private DateTime day = DateTime.Today, savedAt = DateTime.UtcNow;

    /// <summary>From the listener's thread: only remembers the question.</summary>
    public void Heard(int pid, string operation)
    {
        if (pid > 0 && What(operation) is { } what && waiting.Count < MaxWaiting)
            waiting.Enqueue((pid, what, Environment.TickCount64));
    }

    /// <summary>From the guard's loop: finds who asked, and writes the counts every few minutes.</summary>
    public void Save(Store store, Func<int, string> imageOf, bool now = false, DateTime? today = null)
    {
        lock (gate)
        {
            while (waiting.TryPeek(out var q) && (now || Environment.TickCount64 - q.At >= WaitMs) && waiting.TryDequeue(out q))
            {
                var image = imageOf(q.Pid);
                var key = (Rules.Stable(image), q.What);
                counts[key] = (image, counts.GetValueOrDefault(key).Times + 1);
            }
            var date = (today ?? DateTime.Now).Date;
            if (!now && date == day && DateTime.UtcNow - savedAt < TimeSpan.FromMinutes(5))
                return;
            if (counts.Count > 0)
                store.AddAsks(day, counts.Select(c => (c.Key.Program, c.Value.Image, c.Key.What, c.Value.Times)));
            counts.Clear();
            day = date;
            savedAt = DateTime.UtcNow;
        }
    }

    /// <summary>For the window: who asked for what in the last month, and how many times today. With keys, only those programs.</summary>
    public object View(Store store, Func<int, string> imageOf, IReadOnlyCollection<string> keys)
    {
        Save(store, imageOf, now: true);
        return List(store, keys, peeks: false);
    }

    /// <summary>Peeks keeps its counts in the same table; each list shows only its own.</summary>
    internal static object List(Store store, IReadOnlyCollection<string> keys, bool peeks)
    {
        return store.Asks(DateTime.Today.AddDays(1 - KeepDays), DateTime.Today)
            .Where(r => (r.What is Peeks.Keys or Peeks.Copied or Peeks.Screen) == peeks && (keys.Count == 0 || keys.Contains(r.Program)))
            .GroupBy(r => r.Program)
            .Select(g => new
            {
                Program = g.Key, g.First().Image,
                Name = g.First().Image.Length > 0 ? g.First().Image[(g.First().Image.LastIndexOf('\\') + 1)..] : T("непозната програма"),
                Items = g.OrderByDescending(r => r.Times).Select(r => new { r.What, r.Times, r.Today }),
            })
            .OrderByDescending(p => p.Items.Sum(i => i.Times));
    }

    // Class → what it is, and which of its properties are such a number. A question for everything about a disk or the
    // computer is answered with the number too; everything about the processor or Windows is asked for other reasons.
    private static readonly Dictionary<string, (string What, string[] Numbers, bool Whole)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Win32_DiskDrive"] = ("disk", new[] { "SerialNumber" }, true),
        ["Win32_PhysicalMedia"] = ("disk", new[] { "SerialNumber" }, true),
        ["MSFT_PhysicalDisk"] = ("disk", new[] { "SerialNumber", "UniqueId" }, true),
        ["MSFT_Disk"] = ("disk", new[] { "SerialNumber", "UniqueId" }, true),
        ["Win32_ComputerSystemProduct"] = ("computer", new[] { "UUID", "IdentifyingNumber" }, true),
        ["Win32_BaseBoard"] = ("computer", new[] { "SerialNumber" }, true),
        ["Win32_BIOS"] = ("computer", new[] { "SerialNumber" }, true),
        ["Win32_SystemEnclosure"] = ("computer", new[] { "SerialNumber", "SMBIOSAssetTag" }, true),
        ["Win32_Processor"] = ("processor", new[] { "ProcessorId", "SerialNumber" }, false),
        ["Win32_OperatingSystem"] = ("windows", new[] { "SerialNumber" }, false),
        ["Win32_NetworkAdapter"] = ("network", new[] { "MACAddress" }, false),
        ["Win32_NetworkAdapterConfiguration"] = ("network", new[] { "MACAddress" }, false),
    };

    private static readonly Regex Select = new(@"\bselect\s+(.+?)\s+from\s+(\w+)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    // Without a question: "CreateInstanceEnum - root\cimv2 : Win32_BIOS", "GetObject - root\cimv2 : Win32_BIOS.Name=…".
    private static readonly Regex Listed = new(@"::(CreateInstanceEnum|GetObject)\w*\s+-\s+.*?:\s*(?:\\\\[^:]*:)?(\w+)(.?)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>"Start IWbemServices::ExecQuery - ROOT\CIMV2 : SELECT SerialNumber FROM Win32_DiskDrive" → "disk".</summary>
    internal static string? What(string operation)
    {
        if (operation.Length > 8000)
            operation = operation[..8000];
        var m = Select.Match(operation);
        if (m.Success)
        {
            if (!Known.TryGetValue(m.Groups[2].Value, out var k))
                return null;
            var asked = m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries);
            return asked.Any(a => a == "*" ? k.Whole : k.Numbers.Contains(a[(a.LastIndexOf('.') + 1)..], StringComparer.OrdinalIgnoreCase)) ? k.What : null;
        }
        m = Listed.Match(operation);
        // GetObject with only the name of a class asks what such things have, not for the things themselves.
        return m.Success && Known.TryGetValue(m.Groups[2].Value, out var l) && l.Whole &&
               (m.Groups[1].Value.StartsWith("Create", StringComparison.OrdinalIgnoreCase) || m.Groups[3].Value is "." or "=") ? l.What : null;
    }
}
