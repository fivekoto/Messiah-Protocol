using System.Globalization;
using System.Runtime.InteropServices;

namespace Messiah.Core;

/// <summary>
/// Which programs and services keep the processor busy, while you work and while you are away. One look at all processes
/// every few seconds: Windows itself counts the time of each, here only the difference since the last look is added up.
/// </summary>
internal sealed class Load
{
    public const int KeepDays = 31;
    /// <summary>This long without mouse and keyboard, and nothing on the full screen: you are away.</summary>
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(5);
    // Less than this in an hour is nobody's business: it keeps the records small.
    private const long Least = 1000;
    private const string ServicePrefix = "service|";

    /// <summary>One process as Windows lists it. Times are in ten-millionths of a second.</summary>
    internal readonly record struct Row(int Pid, int Parent, long Created, long Busy, string Name);

    private sealed class Known
    {
        public long Created, Busy;
        public string Key = "", Image = "";
        public bool Seen;
    }

    private sealed class Sum
    {
        public string Image = "";
        public long Ms;
    }

    private readonly object gate = new();
    private readonly Dictionary<int, Known> known = new();
    private readonly Dictionary<(bool Away, string Program), Sum> sums = new();
    private readonly Dictionary<string, (string Image, double Percent)> last = new();
    private readonly long[] measured = new long[2];
    private readonly Miner miner = new();
    private DateTime hour = HourOf(DateTime.Now), savedAt = DateTime.UtcNow, servicesAt;
    private Dictionary<int, string> services = new();
    private long lookedAt = long.MinValue, startedAt;

    // For the tests: other processes, services and clock.
    internal Func<List<Row>> Look = Processes;
    internal Func<Dictionary<int, string>> ServicesOf = Services;
    internal static int Cores = Environment.ProcessorCount;

    private static DateTime HourOf(DateTime t) => t.Date.AddHours(t.Hour);

    /// <summary>Away, from what the window says; without it, only when nobody is signed in.</summary>
    internal static bool IsAway(TimeSpan? idle, bool fullScreen, Func<bool> signedIn) =>
        idle is { } quiet ? quiet >= AwayAfter && !fullScreen : !signedIn();

    /// <summary>One look. Returns a signal when an unknown program works hard only while you are away.</summary>
    public Signal? Tick(Store store, Func<int, string> imageOf, bool away, DateTime now, long tick)
    {
        lock (gate)
        {
            if (HourOf(now) != hour)
                Write(store, HourOf(now), all: true);
            else if (DateTime.UtcNow - savedAt >= SaveEvery)
                Write(store, hour, all: false);

            var rows = Look();
            if (rows.Count == 0)
                return null;
            var passed = lookedAt == long.MinValue ? 0 : tick - lookedAt;
            // After sleep, or a guard that was held up for long, it is not known how the time was shared: start again.
            var counts = passed is > 0 and < 90_000;
            var before = startedAt;
            lookedAt = tick;
            startedAt = now.ToFileTime();
            foreach (var k in known.Values)
                k.Seen = false;
            last.Clear();
            Dictionary<int, Row>? byPid = null;
            foreach (var r in rows)
            {
                if (r.Pid == 0) // the time nobody used
                    continue;
                long used;
                if (known.TryGetValue(r.Pid, out var k) && k.Created == r.Created)
                    used = r.Busy - k.Busy;
                else
                {
                    byPid ??= rows.ToDictionary(x => x.Pid);
                    var (key, image) = Who(r, byPid, imageOf);
                    known[r.Pid] = k = new Known { Created = r.Created, Key = key, Image = image };
                    used = r.Created >= before ? r.Busy : 0; // one that began since the last look did all of it since then
                }
                k.Busy = r.Busy;
                k.Seen = true;
                if (!counts || used <= 0)
                    continue;
                if (!sums.TryGetValue((away, k.Key), out var s))
                    sums[(away, k.Key)] = s = new Sum();
                s.Image = k.Image;
                s.Ms += used / 10_000;
                last[k.Key] = (k.Image, last.GetValueOrDefault(k.Key).Percent + used / 10_000.0 / passed / Cores * 100);
            }
            foreach (var gone in known.Where(x => !x.Value.Seen).Select(x => x.Key).ToList())
                known.Remove(gone);
            if (!counts)
                return null;
            measured[away ? 1 : 0] += passed;
            return miner.Look(last, away, passed, now);
        }
    }

    /// <summary>What its time is counted under: the services inside it, the program it works for, or itself.</summary>
    private (string Key, string Image) Who(Row r, Dictionary<int, Row> all, Func<int, string> imageOf)
    {
        // The window of many programs is drawn by a shared part of Windows: that work is theirs.
        for (var depth = 0; depth < 8 && Rules.Shared.Contains(r.Name) && all.TryGetValue(r.Parent, out var parent) && parent.Created <= r.Created; depth++)
            r = parent;
        var image = r.Pid == 4 ? "System" : imageOf(r.Pid) is { Length: > 0 } path ? path : r.Name;
        if (r.Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)) // only the real one is in Windows' list of services
        {
            if (!services.ContainsKey(r.Pid) && DateTime.UtcNow - servicesAt > TimeSpan.FromSeconds(5) || services.Count == 0)
            {
                services = ServicesOf();
                servicesAt = DateTime.UtcNow;
            }
            if (services.TryGetValue(r.Pid, out var names))
                return (ServicePrefix + names, image);
        }
        return (Rules.Stable(image), image);
    }

    /// <summary>The share of the whole processor these programs take now; "windows" stands for Windows itself and its services.</summary>
    public double NowOf(IEnumerable<string> keys, bool windows)
    {
        var wanted = keys.ToHashSet();
        lock (gate)
            return Round(last.Where(x => wanted.Contains(x.Key) || windows && (x.Key == "system" || x.Key.StartsWith(ServicePrefix))).Sum(x => x.Value.Percent));
    }

    public void Save(Store store)
    {
        lock (gate)
            Write(store, HourOf(DateTime.Now), all: false);
    }

    private void Write(Store store, DateTime next, bool all)
    {
        // What is still too little waits for more, until its hour ends.
        all |= next != hour;
        var rows = sums.Where(s => s.Value.Ms >= Least).Select(s => (s.Key.Away, s.Key.Program, s.Value.Image, s.Value.Ms)).ToList();
        for (var i = 0; i < 2; i++)
            if (measured[i] > 0)
                rows.Add((i == 1, "", "", measured[i]));
        store.AddLoad(hour, rows);
        Array.Clear(measured);
        if (all)
            sums.Clear();
        else
            foreach (var r in rows)
                sums.Remove((r.Away, r.Program));
        hour = next;
        savedAt = DateTime.UtcNow;
    }

    // --- For the window ----------------------------------------------------------------------------

    /// <summary>The busiest programs over a period (0 days: at this moment), apart for when you work and when you are away.</summary>
    public object View(Store store, int days)
    {
        // The process of each program that did the most, for the buttons. 0: it does not run now.
        Dictionary<string, int> pids;
        lock (gate)
            pids = known.GroupBy(k => k.Value.Key).ToDictionary(g => g.Key, g => g.MaxBy(k => k.Value.Busy).Key);
        if (days <= 0)
        {
            List<KeyValuePair<string, (string Image, double Percent)>> moment;
            lock (gate)
                moment = last.ToList(); // names and signatures can take a while: not while the guard waits
            return new
            {
                Now = true, Total = Round(Math.Min(100, moment.Sum(x => x.Value.Percent))),
                Work = new { Seconds = 0L, Programs = moment.Where(x => x.Value.Percent >= .05).OrderByDescending(x => x.Value.Percent).Take(40)
                    .Select(x => Shown(x.Key, x.Value.Image, x.Value.Percent, pids)).ToList() },
            };
        }
        Save(store);
        var from = DateTime.Today.AddDays(1 - Math.Clamp(days, 1, KeepDays));
        var rows = store.Load(from);
        object Part(bool away)
        {
            var ms = rows.Where(r => r.Away == away && r.Program == "").Sum(r => r.Ms);
            return new
            {
                Seconds = ms / 1000,
                Programs = rows.Where(r => r.Away == away && r.Program != "" && ms > 0).Select(r => (r, Percent: Share(r.Ms, ms))).Where(x => x.Percent >= .05)
                    .OrderByDescending(x => x.Percent).Take(40).Select(x => Shown(x.r.Program, x.r.Image, x.Percent, pids, x.r.Ms)).ToList(),
            };
        }
        return new { Now = false, First = store.LoadFirst(), From = from.ToString("yyyy-MM-dd"), Work = Part(false), Away = Part(true) };
    }

    /// <summary>One program over the period: by hour for a day, otherwise by day.</summary>
    public object Of(Store store, int days, string program)
    {
        Save(store);
        days = Math.Clamp(days, 1, KeepDays);
        var from = DateTime.Today.AddDays(1 - days);
        var rows = store.LoadOf(from, program, byDay: days > 1);
        object Slot(string at)
        {
            double? Part(bool away)
            {
                var ms = rows.Where(r => r.At == at && r.Away == away && r.Program == "").Sum(r => r.Ms);
                return ms == 0 ? null : Round(Share(rows.Where(r => r.At == at && r.Away == away && r.Program != "").Sum(r => r.Ms), ms));
            }
            return new { At = at, Work = Part(false), Away = Part(true) };
        }
        return new
        {
            Hours = days == 1,
            Slots = days == 1 ? Enumerable.Range(0, 24).Select(h => Slot(h.ToString(CultureInfo.InvariantCulture))).ToList()
                : Enumerable.Range(0, days).Select(d => Slot(from.AddDays(d).ToString("yyyy-MM-dd"))).ToList(),
        };
    }

    /// <summary>For the model on this computer: the same lists, short.</summary>
    public object Facts(Store store, int days)
    {
        Save(store);
        var rows = store.Load(DateTime.Today.AddDays(1 - Math.Clamp(days, 1, KeepDays)));
        List<object> Most(bool away)
        {
            var ms = rows.Where(r => r.Away == away && r.Program == "").Sum(r => r.Ms);
            return rows.Where(r => r.Away == away && r.Program != "" && ms > 0).OrderByDescending(r => r.Ms).Take(6)
                .Select(r => (object)new { Program = NameOf(r.Program, r.Image), PercentOfProcessor = Round(Share(r.Ms, ms)) }).ToList();
        }
        return new { BusiestWhileYouWork = Most(false), BusiestWhileYouAreAway = Most(true) };
    }

    private static double Share(long busy, long measuredMs) => measuredMs <= 0 ? 0 : Math.Min(100, 100.0 * busy / measuredMs / Cores);
    private static double Round(double x) => Math.Round(x, x < 10 ? 2 : 1);

    private static object Shown(string key, string image, double percent, Dictionary<string, int> pids, long ms = 0)
    {
        var service = key.StartsWith(ServicePrefix) ? key[ServicePrefix.Length..] : null;
        var file = image.Contains('\\');
        return new
        {
            Key = key, Name = NameOf(key, image), Image = image, Service = service, Says = Says(service, image), Percent = Round(percent), Seconds = ms / 1000,
            Pid = service == null ? pids.GetValueOrDefault(key) : 0,
            Unknown = service == null && file && Miner.IsUnknown(image),
        };
    }

    internal static string NameOf(string key, string image)
    {
        if (!key.StartsWith(ServicePrefix))
            return image == "System" ? T("Ядрото на Windows") : WindowsWords.TryGetValue(Path.GetFileName(image), out var w) && Trust.Genuine(image) ? w.Name
                : image.Contains('\\') ? Labels.Of(image) : image;
        var names = key[ServicePrefix.Length..].Split(',');
        var said = names.Select(n => ServiceWords.TryGetValue(n, out var s) ? s.Name : Title(n)).ToList();
        return said.Count <= 2 ? string.Join(", ", said) : T($"{said[0]} и още {said.Count - 1}");
    }

    private static string? Says(string? service, string image)
    {
        if (service == null)
            return image == "System" ? T("дискове, мрежа и драйвери") : WindowsWords.TryGetValue(Path.GetFileName(image), out var w) && Trust.Genuine(image) ? w.Text : null;
        var names = service.Split(',');
        return names.Length > 1 ? T($"{names.Length} услуги в един процес, не могат да се разделят") :
            ServiceWords.TryGetValue(names[0], out var s) ? s.Text : T("услуга");
    }

    // The parts of Windows that most often keep the processor busy, in plain words.
    private static readonly Dictionary<string, (string Name, string Text)> WindowsWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng.exe"] = (T("Антивирусната на Windows"), T("проверява файловете")),
        ["dwm.exe"] = (T("Екранът на Windows"), T("рисува прозорците")),
        ["explorer.exe"] = (T("Папки и лента на Windows"), T("папките, менюто и лентата долу")),
        ["SearchIndexer.exe"] = (T("Търсенето на Windows"), T("подрежда файловете ти, за да ги намираш бързо")),
        ["TiWorker.exe"] = (T("Обновяване на Windows"), T("слага обновления")),
        ["TrustedInstaller.exe"] = (T("Обновяване на Windows"), T("слага обновления")),
        ["CompatTelRunner.exe"] = (T("Проверка за съвместимост"), T("Windows преглежда програмите ти и праща данни на Microsoft")),
        ["WmiPrvSE.exe"] = (T("Сведения за компютъра"), T("отговаря на програми, които питат за компютъра")),
        ["csrss.exe"] = (T("Прозорци на Windows"), T("основна част на Windows")),
        ["lsass.exe"] = (T("Вход в Windows"), T("пази паролите и проверява кой влиза")),
        ["audiodg.exe"] = (T("Звукът на Windows"), T("обработва звука")),
        ["Messiah.exe"] = ("Messiah", T("това сме ние: прозорецът")),
        ["Messiah.Core.exe"] = ("Messiah Core", T("това сме ние: пазачът")),
    };

    private static readonly Dictionary<string, (string Name, string Text)> ServiceWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wuauserv"] = ("Windows Update", T("услуга: търси и слага обновления")),
        ["UsoSvc"] = ("Windows Update", T("услуга: решава кога да се слагат обновленията")),
        ["DoSvc"] = (T("Сваляне на обновления"), T("услуга: сваля обновленията на Windows")),
        ["BITS"] = (T("Сваляне на заден план"), T("услуга: сваля файлове, когато мрежата е свободна")),
        ["SysMain"] = (T("По-бързо пускане"), T("услуга: зарежда отрано програмите, които ползваш често")),
        ["DiagTrack"] = (T("Данни към Microsoft"), T("услуга: праща на Microsoft данни за работата на Windows")),
        ["Winmgmt"] = (T("Сведения за компютъра"), T("услуга: отговаря на програми, които питат за компютъра")),
        ["Schedule"] = (T("Планирани задачи"), T("услуга: пуска задачи по часовник")),
        ["EventLog"] = (T("Дневникът на Windows"), T("услуга: записва какво става в Windows")),
        ["Dnscache"] = (T("Имена в интернет"), T("услуга: намира адресите на сайтовете")),
        ["DPS"] = (T("Търсене на проблеми"), T("услуга: следи дали нещо в Windows не работи")),
        ["PcaSvc"] = (T("Проверка за съвместимост"), T("услуга: следи дали старите програми работят")),
        ["AppXSvc"] = (T("Програми от Microsoft Store"), T("услуга: слага и обновява програми от магазина")),
        ["DcomLaunch"] = (T("Пускане на части на Windows"), T("услуга: основна част на Windows")),
        ["RpcSs"] = (T("Връзка между програмите"), T("услуга: основна част на Windows")),
        ["Audiosrv"] = (T("Звукът на Windows"), T("услуга: пуска звука")),
        ["mpssvc"] = (T("Защитната стена"), T("услуга: пази мрежата")),
        ["Power"] = (T("Захранване"), T("услуга: пести ток и приспива компютъра")),
    };

    // --- What Windows says --------------------------------------------------------------------------

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int kind, IntPtr buffer, int size, out int needed);

    private static int room = 1 << 20;

    /// <summary>All processes with the processor time of each, in one question to Windows.</summary>
    internal static List<Row> Processes()
    {
        var rows = new List<Row>(400);
        if (IntPtr.Size != 8)
            return rows;
        const int tooSmall = unchecked((int)0xC0000004);
        var buffer = Marshal.AllocHGlobal(room);
        try
        {
            int status;
            while ((status = NtQuerySystemInformation(5, buffer, room, out var needed)) == tooSmall && room < 1 << 27)
            {
                room = Math.Max(room, needed) + (256 << 10);
                Marshal.FreeHGlobal(buffer);
                buffer = IntPtr.Zero;
                buffer = Marshal.AllocHGlobal(room);
            }
            if (status != 0)
                return rows;
            for (var at = buffer; ;)
            {
                var text = Marshal.ReadIntPtr(at, 64);
                rows.Add(new((int)Marshal.ReadInt64(at, 80), (int)Marshal.ReadInt64(at, 88), Marshal.ReadInt64(at, 32), Marshal.ReadInt64(at, 40) + Marshal.ReadInt64(at, 48),
                    text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, (ushort)Marshal.ReadInt16(at, 56) / 2)));
                var next = Marshal.ReadInt32(at);
                if (next == 0)
                    return rows;
                at += next;
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool EnumServicesStatusEx(IntPtr manager, int level, int type, int state, IntPtr buffer, int size, out int needed, out int count, ref int resume, string? group);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetServiceDisplayName(IntPtr manager, string name, System.Text.StringBuilder display, ref int size);

    /// <summary>Process → the services inside it, by name. A service made for one person ends with "_" and a number: left out.</summary>
    internal static Dictionary<int, string> Services()
    {
        var found = new Dictionary<int, SortedSet<string>>();
        const int services = 0x30, running = 1; // those with a process
        var manager = OpenSCManager(null, null, 0x0004);
        if (manager == IntPtr.Zero)
            return new();
        var buffer = IntPtr.Zero;
        try
        {
            var resume = 0;
            EnumServicesStatusEx(manager, 0, services | 0x40, running, IntPtr.Zero, 0, out var size, out _, ref resume, null);
            size += 16 << 10;
            buffer = Marshal.AllocHGlobal(size);
            resume = 0;
            if (!EnumServicesStatusEx(manager, 0, services | 0x40, running, buffer, size, out _, out var count, ref resume, null))
                return new();
            // Two texts, then nine numbers; the eighth is the process.
            for (var i = 0; i < count; i++)
            {
                var at = buffer + i * 56;
                var pid = Marshal.ReadInt32(at, 16 + 7 * 4);
                if (pid == 0 || Marshal.PtrToStringUni(Marshal.ReadIntPtr(at)) is not { Length: > 0 } name)
                    continue;
                if (!found.TryGetValue(pid, out var set))
                    found[pid] = set = new(StringComparer.OrdinalIgnoreCase);
                set.Add(Plain(name));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(manager);
        }
        return found.ToDictionary(f => f.Key, f => string.Join(',', f.Value));
    }

    internal static string Plain(string service)
    {
        var at = service.LastIndexOf('_');
        return at > 0 && service.Length - at is > 4 and < 18 && service.AsSpan(at + 1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0 ? service[..at] : service;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> titles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What Windows calls a service, in the language of Windows.</summary>
    private static string Title(string service) => titles.GetOrAdd(service, name =>
    {
        var manager = OpenSCManager(null, null, 0x0001);
        if (manager == IntPtr.Zero)
            return name;
        try
        {
            var size = 256;
            var text = new System.Text.StringBuilder(size);
            return GetServiceDisplayName(manager, name, text, ref size) && text.Length > 0 ? text.ToString() : name;
        }
        finally { CloseServiceHandle(manager); }
    });

    [DllImport("kernel32.dll")]
    private static extern int WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int what, out IntPtr text, out int bytes);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    /// <summary>Is somebody signed in at the screen? When Windows does not tell: yes.</summary>
    internal static bool SomebodySignedIn()
    {
        const int userName = 5;
        if (!WTSQuerySessionInformation(IntPtr.Zero, WTSGetActiveConsoleSessionId(), userName, out var text, out _))
            return true;
        try { return Marshal.PtrToStringUni(text) is { Length: > 0 }; }
        finally { WTSFreeMemory(text); }
    }
}

/// <summary>
/// Hidden mining of cryptocurrency: a program nobody has signed keeps the processor busy for long while you are away, and
/// keeps quiet while you work. One that worked as hard before you left was started by you: no signal.
/// </summary>
internal sealed class Miner
{
    internal const double Busy = 15; // percent of the whole processor, on average
    internal static readonly TimeSpan Long = TimeSpan.FromMinutes(30);

    private sealed class Track
    {
        public string Image = "";
        public double AwayMs, AwaySum, WorkMs, WorkSum;
        public DateTime Seen, Told;
    }

    private readonly Dictionary<string, Track> tracks = new();
    private static string WindowsFolder => Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    /// <summary>Without a valid signature and not a part of Windows.</summary>
    internal static bool IsUnknown(string image) =>
        !Path.GetFileName(image).StartsWith("Messiah.", StringComparison.OrdinalIgnoreCase) && IsUnsigned(image);

    internal static bool IsUnsigned(string image) =>
        image.Contains('\\') && !(image.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase) && Trust.Genuine(image)) && Trust.Signer(image) == null;

    internal Signal? Look(Dictionary<string, (string Image, double Percent)> last, bool away, long ms, DateTime now)
    {
        // Followed from the first time it works hard; one that is still is not.
        foreach (var (key, x) in last)
            if (x.Percent >= Busy && !tracks.ContainsKey(key) && x.Image.Contains('\\') && tracks.Count < 200)
                tracks[key] = new Track { Image = x.Image };
        Signal? found = null;
        foreach (var (key, t) in tracks.ToList())
        {
            var percent = last.TryGetValue(key, out var x) ? x.Percent : 0;
            if (percent >= 1)
                t.Seen = now;
            else if (now - t.Seen > TimeSpan.FromHours(12) && now - t.Told > TimeSpan.FromDays(1))
            {
                tracks.Remove(key);
                continue;
            }
            // Averages of about the last half hour of each kind.
            if (away)
                Add(ref t.AwayMs, ref t.AwaySum, percent, ms);
            else
                Add(ref t.WorkMs, ref t.WorkSum, percent, ms);
            if (!away || found != null || t.AwayMs < Long.TotalMilliseconds || now - t.Told < TimeSpan.FromDays(1))
                continue;
            var average = t.AwaySum / t.AwayMs;
            if (average < Busy || t.WorkMs > 0 && t.WorkSum / t.WorkMs > average / 2 || !IsUnknown(t.Image))
                continue;
            t.Told = now;
            found = Signal(key, t.Image, average);
        }
        return found;
    }

    private static void Add(ref double ms, ref double sum, double percent, long passed)
    {
        ms += passed;
        sum += percent * passed;
        if (ms <= Long.TotalMilliseconds * 1.2)
            return;
        var keep = Long.TotalMilliseconds * 1.2 / ms;
        ms *= keep;
        sum *= keep;
    }

    private static Signal Signal(string key, string image, double percent)
    {
        var name = Path.GetFileName(image);
        var share = percent.ToString("0", CultureInfo.InvariantCulture);
        return new Signal
        {
            Kind = "hidden-load", Severity = Severity.Yellow, Process = name, Image = image,
            Title = T($"{name} товари процесора, докато те няма"),
            What = T($"{image} взема средно {share}% от целия процесор, докато не си на компютъра, а докато работиш, почти не личи. Няма подпис на производител."),
            Why = T("Така изглежда скритото копаене на криптовалута: за чужда сметка, с твоя ток. Не е доказателство: и полезна програма може да работи, когато компютърът е свободен."),
            Todo = T("Ако ти си я пуснал, натисни „Това е нормално“. Ако не я познаваш, провери файла ѝ за вируси и я спри."),
            Key = "hidden-load|" + key,
        };
    }
}
