using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// Your files on their way through other hands: one program packs or copies them and another, not started by it, sends
/// them; one hands them to another inside this computer; or somebody copies them to a USB disk.
/// </summary>
internal sealed partial class EtwMonitor
{
    /// <summary>A file made by a program: a copy of one of yours, or (Original null) an archive of what the maker read.</summary>
    private sealed record Made(Proc Maker, string? Original, DateTime At);

    private const int MadeMax = 3000, HandedBytes = 64 * 1024, UsbFiles = 10;
    private static readonly TimeSpan MadeFor = TimeSpan.FromHours(24);
    // Also while it is being written: name.zip.tmp.
    private static readonly Regex Archive = new(@"^(.+\.(zip|7z|rar|tar|tgz|gz|bz2|xz|zst|cab|iso|wim))(\.\w{1,8})?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Dictionary<string, Made> made = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>how: Windows' create disposition (1 opens what is there, the others may make the file).</summary>
    internal void Follow(int pid, string path, int how)
    {
        if (how == 1 && made.Count == 0)
            return;
        lock (gate)
        {
            if (how is 1 or 3 && made.TryGetValue(path, out var m) && DateTime.Now - m.At < MadeFor)
            {
                var reader = Get(pid);
                if (reader != m.Maker && !reader.IsReader)
                    Arrived(reader, path, m);
            }
            if (how == 1 || (how == 3 && made.ContainsKey(path)))
                return;
            var p = Get(pid);
            var usb = UsbDrives.Holds(path);
            if (p.ByName.Count > 0 && p.ByName.TryGetValue(Path.GetFileName(path), out var original) &&
                !original.Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                if (usb && char.ToUpperInvariant(original[0]) != char.ToUpperInvariant(path[0]))
                    OnUsb(p, path, original);
                if (!Rules.IsPersonalData(path))
                    Remember(path, new Made(p, original, DateTime.Now));
            }
            else if (!p.IsReader && Archive.Match(path) is { Success: true } a)
            {
                // What goes into it is read after it is made, so its maker is asked only when someone opens it.
                Remember(a.Groups[1].Value, new Made(p, null, DateTime.Now));
                if (usb)
                    OnUsb(p, a.Groups[1].Value, null);
            }
        }
    }

    private void Remember(string path, Made m)
    {
        if (made.Count >= MadeMax)
            foreach (var old in made.OrderBy(kv => kv.Value.At).Take(MadeMax / 3).Select(kv => kv.Key).ToList())
                made.Remove(old);
        made[path] = m;
    }

    private void Arrived(Proc p, string path, Made m)
    {
        if (m.Original is { } original)
        {
            // The same name alone is not a copy (index.js, readme.txt): the size must be the same too.
            if (SizeOf(path) is { } a && SizeOf(original) is { } b && a != b)
                return;
            Carry(p, m.Maker, new[] { KeyValuePair.Create(original, new Proc.Opened(Rules.Secret(original, ""), m.Maker.Name, DateTime.Now)) },
                T($"{m.Maker.Name} направи копие: {People.Short(path)}"));
        }
        else
            Carry(p, m.Maker, m.Maker.Fresh.ToList(), T($"{m.Maker.Name} направи архива {People.Short(path)}"));
    }

    private static long? SizeOf(string path)
    {
        if (path.StartsWith(@"\\"))
            return null;
        try { return new FileInfo(path) is { Exists: true } f ? f.Length : null; }
        catch { return null; }
    }

    /// <summary>From here on what p sends can hold these files, as if it had opened them itself.</summary>
    private void Carry(Proc p, Proc from, IReadOnlyCollection<KeyValuePair<string, Proc.Opened>> files, string way)
    {
        // Two parts of one program: the program that started both already answers for them.
        if (files.Count == 0 || p.SelfAndAncestors().Intersect(from.SelfAndAncestors()).Any())
            return;
        var news = files.Where(f => !p.Fresh.ContainsKey(f.Key)).ToList();
        if (news.Count == 0)
            return;
        FlushUdp(); // sent before this
        foreach (var (path, opened) in news)
            p.Remember(path, opened);
        foreach (var a in p.SelfAndAncestors())
            a.TreeRead += news.Count;
        if (p.Carried.Count < 20)
            p.Carried.Add(way);
        CheckLeak(p);
    }

    // --- Handed over inside the computer -----------------------------------------------------------------

    private sealed class Handing
    {
        public required Proc From;
        public long Bytes, At;
        public int Told;
    }

    // By the port it goes to. Only a program that took the connection counts as the receiver: a web page loaded from a
    // server on this computer is not your files going to the browser.
    private readonly Dictionary<int, Handing> handing = new();

    private void HandsOver(int pid, string addr, int port, int size)
    {
        lock (gate)
        {
            if (!live.TryGetValue(pid, out var p) || p.Fresh.Count == 0 || p.IsReader || p.Inbound.ContainsKey(addr + ":" + port))
                return;
            if (!handing.TryGetValue(port, out var h) || h.From != p || Environment.TickCount64 - h.At > 600_000)
            {
                if (handing.Count > 1000)
                    handing.Clear();
                handing[port] = h = new Handing { From = p };
            }
            h.Bytes += size;
            h.At = Environment.TickCount64;
        }
    }

    private void HandedTo(int pid, System.Net.IPAddress addr, int ownPort, int port)
    {
        if (handing.Count == 0 || pid == ownPid)
            return;
        lock (gate)
        {
            if (!handing.TryGetValue(ownPort, out var h) || h.Bytes < HandedBytes || h.From.Fresh.Count <= h.Told ||
                !live.TryGetValue(pid, out var p) || p == h.From || p.IsReader || !p.Inbound.ContainsKey(addr + ":" + port))
                return;
            h.Told = h.From.Fresh.Count;
            Carry(p, h.From, h.From.Fresh.ToList(), T($"{h.From.Name} ги подаде на {p.Name} вътре в компютъра"));
        }
    }

    // --- Copied to a USB disk -----------------------------------------------------------------------------

    private sealed class UsbCopy
    {
        public readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase); // yours → on the disk
        public bool Archive;
        public DateTime First = DateTime.Now, Last;
        public DateTime? Told;
    }

    private readonly Dictionary<(Proc P, char Drive), UsbCopy> usbCopies = new();

    private void OnUsb(Proc p, string path, string? original)
    {
        var key = (p, char.ToUpperInvariant(path[0]));
        if (!usbCopies.TryGetValue(key, out var c))
            usbCopies[key] = c = new UsbCopy();
        c.Last = DateTime.Now;
        if (original == null)
            c.Archive = true;
        else if (c.Files.Count < 5000)
            c.Files[original] = path;
    }

    /// <summary>Called every few seconds. One signal when the copying pauses, so it tells the whole of it.</summary>
    internal void CheckUsb(DateTime now)
    {
        lock (gate)
            foreach (var ((p, drive), c) in usbCopies.ToList())
            {
                if (now - c.Last > Again)
                {
                    usbCopies.Remove((p, drive));
                    continue;
                }
                if (c.Told is { } told ? now - told < Again : now - c.Last < TimeSpan.FromSeconds(15) && now - c.First < TimeSpan.FromMinutes(1))
                    continue;
                var files = c.Files.Take(1000).Where(f => SizeOf(f.Key) is not { } a || SizeOf(f.Value) is not { } b || a == b).Select(f => f.Key)
                    .Concat(c.Files.Skip(1000).Select(f => f.Key))
                    .Concat(c.Archive ? p.Fresh.Keys : Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var secrets = files.Select(f => Rules.Secret(f, "")).Where(s => s != null).Distinct().ToList();
                if (files.Count < UsbFiles && secrets.Count == 0)
                    continue;
                c.Told = now;
                c.Files.Clear();
                c.Archive = false;
                RaiseUsb(p, drive, files, secrets!);
            }
    }

    private void RaiseUsb(Proc p, char drive, List<string> files, List<string> secrets)
    {
        var away = Idle() is { } idle && idle >= Away;
        var severity = away || secrets.Count > 0 ? Severity.Red : Severity.Yellow;
        var byHand = p.IsRoot && p.Name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        bus.Raise(new Signal
        {
            Kind = "usb-copy", Severity = severity, Learnable = false,
            Title = T($"{p.Name} копира твои файлове на USB диск") + (away ? T(", докато те нямаше") : ""),
            What = (files.Count > 1 ? T($"{p.Name} копира {files.Count} твои файла на диск {drive}:, включен по USB.") : T($"{p.Name} копира твой файл на диск {drive}:, включен по USB.")) +
                   (secrets.Count > 0 ? T("\n\nВнимание, сред тях има: ") + string.Join(", ", secrets) + "." : "") +
                   T("\n\nФайлове:") + string.Concat(files.OrderBy(f => Rules.Secret(f, "") == null).Take(5).Select(f => "\n• " + People.Short(f))) +
                   (files.Count > 5 ? T($"\n• и още {files.Count - 5}") : "") +
                   (byHand ? T("\n\nТова е обикновеното копиране в Windows: някой пред компютъра го е направил.") : T("\n\nКой го е пуснал: ") + p.Chain()),
            Why = T("С флашка могат да се изнесат много файлове за минути, без нищо да мине през интернет."),
            Todo = T("Ако ти копираш (например архив), натисни „Това е нормално“: важи за тази програма и този диск. Ако не си ти, извади диска и виж кой е бил на компютъра."),
            Key = $"usb-copy|{p.KeyProgram}|{UsbDrives.Id(drive)}{(severity == Severity.Red ? "|red" : "")}",
            Pid = p.Pid, Process = p.Name, Image = p.Image, Facts = p.Facts(),
        });
    }
}
