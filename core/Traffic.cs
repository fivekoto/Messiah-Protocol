using System.Net;
using System.Net.Sockets;

namespace Messiah.Core;

/// <summary>
/// How much each program sent and received, by day, the internet apart from the network at home. Only amounts:
/// no addresses and no content. Counted in memory and written every few minutes.
/// </summary>
internal sealed class Traffic
{
    public const int KeepMonths = 13;
    /// <summary>What each program did is also kept by pieces of the day this long, for going back in time.</summary>
    public const int SlotMinutes = 5, KeepSlotDays = 8;
    private readonly Dictionary<string, (string Image, int[] N)> touched = new();

    internal static DateTime TimeOf(long slot) => new DateTime(slot * SlotMinutes * TimeSpan.TicksPerMinute, DateTimeKind.Utc).ToLocalTime();
    internal static long SlotOf(DateTime utc) => utc.Ticks / TimeSpan.TicksPerMinute / SlotMinutes;

    /// <summary>A program opened, changed or deleted a file of yours, each file once. Only how many.</summary>
    public void Touched(Proc p, Touch what)
    {
        lock (gate)
        {
            var key = KeyOf(p);
            if (!touched.TryGetValue(key, out var t))
                touched[key] = t = (p.Image, new int[4]);
            t.N[(int)what]++;
        }
    }

    private sealed class Flow
    {
        public string Image = "";
        public long Sent, Received, HomeSent, HomeReceived;
        /// <summary>How much went to and came from each address on the internet since the last save.</summary>
        public readonly Dictionary<IPAddress, (long Sent, long Received)> With = new();
    }

    /// <summary>Whom a program talks to is kept by day, but not as long as the amounts.</summary>
    public const int KeepTalkDays = 31;
    // A peer-to-peer program meets thousands: the rest is counted together, as unknown.
    private const int MaxAddresses = 1000;
    private HashSet<IPAddress> own = OwnAddresses();

    private readonly Dictionary<string, Flow> flows = new();
    private readonly object gate = new();
    private DateTime day = DateTime.Today, savedAt = DateTime.UtcNow;

    /// <summary>The internet traffic of a program since the guard started, for the living start page.</summary>
    internal sealed class Pulse
    {
        public long Sent, Received, At;
        /// <summary>How busy it is lately: bytes, halved every half a minute.</summary>
        public double Busy;
        public double BusyAt(long tick) => Busy * Math.Pow(.5, (tick - At) / 30_000.0);
    }

    private readonly Dictionary<string, Pulse> pulses = new();

    /// <summary>Versions of a program are one program; its path is worked out once per process.</summary>
    public void Add(Proc p, long bytes, bool sent, bool home, IPAddress? with = null, IPAddress? other = null)
    {
        var key = KeyOf(p);
        lock (gate)
        {
            if (!home)
                Beat(key, bytes, sent, Environment.TickCount64);
            if (!flows.TryGetValue(key, out var f))
                flows[key] = f = new Flow();
            f.Image = p.Image;
            if (home && sent) f.HomeSent += bytes;
            else if (home) f.HomeReceived += bytes;
            else if (sent) f.Sent += bytes;
            else f.Received += bytes;
            if (home)
                return;
            // Windows may give either end first: the one that is this computer or the home network is not who it talks to.
            if (with == null || other != null && (IsHome(with) || own.Contains(with)))
                with = other;
            if (with == null || !f.With.ContainsKey(with) && f.With.Count >= MaxAddresses)
                with = IPAddress.None;
            var w = f.With.GetValueOrDefault(with);
            f.With[with] = sent ? (w.Sent + bytes, w.Received) : (w.Sent, w.Received + bytes);
        }
    }

    // By company, country and tracker: that is what you are shown, and far fewer rows than addresses.
    private static IEnumerable<(string Program, string Owner, string Country, string Tracker, long Sent, long Received)> Talks(IEnumerable<KeyValuePair<string, Flow>> flows) =>
        flows.SelectMany(f => f.Value.With.Select(w =>
        {
            var ip = w.Key.IsIPv4MappedToIPv6 ? w.Key.MapToIPv4() : w.Key;
            var o = Owners.Of(ip);
            return (Program: f.Key, Owner: o?.Name ?? "", Country: o?.Country ?? "", Tracker: Names.Tracker(ip.ToString()) ?? "", w.Value.Sent, w.Value.Received);
        }))
        .GroupBy(t => (t.Program, t.Owner, t.Country, t.Tracker))
        .Select(g => (g.Key.Program, g.Key.Owner, g.Key.Country, g.Key.Tracker, g.Sum(t => t.Sent), g.Sum(t => t.Received)));

    /// <summary>A program that shows sites: which ones is your own business, so Messiah does not write them down.</summary>
    public static bool Browses(string image)
    {
        var name = Path.GetFileName(image);
        return Rules.Browsers.Contains(name) || name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);
    }

    // The largest sites of each program under the company whose addresses they are.
    private static IEnumerable<(string Program, string Owner, string Country, string Site, long N)> Sites(IEnumerable<KeyValuePair<string, Flow>> flows) =>
        flows.Where(f => !Browses(f.Value.Image)).SelectMany(f => f.Value.With.Select(w =>
        {
            var ip = w.Key.IsIPv4MappedToIPv6 ? w.Key.MapToIPv4() : w.Key;
            var o = Owners.Of(ip);
            return (Program: f.Key, Owner: o?.Name ?? "", Country: o?.Country ?? "", Site: Names.Site(ip.ToString()) ?? "", N: w.Value.Sent + w.Value.Received);
        }).Where(s => s.Site.Length > 0).GroupBy(s => (s.Program, s.Owner, s.Country, s.Site))
            .Select(g => (g.Key.Program, g.Key.Owner, g.Key.Country, g.Key.Site, N: g.Sum(s => s.N))).OrderByDescending(s => s.N).Take(50));

    private static HashSet<IPAddress> OwnAddresses()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => new IPAddress(a.Address.GetAddressBytes())).ToHashSet();
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { return new(); }
    }

    public static string KeyOf(Proc p)
    {
        if (!ReferenceEquals(p.TrafficImage, p.Image))
        {
            p.TrafficImage = p.Image;
            p.TrafficKey = Rules.Stable(p.Image);
        }
        return p.TrafficKey;
    }

    private void Beat(string key, long bytes, bool sent, long tick)
    {
        if (!pulses.TryGetValue(key, out var p))
        {
            if (pulses.Count >= 2000)
                foreach (var old in pulses.OrderBy(x => x.Value.At).Take(1000).Select(x => x.Key).ToList())
                    pulses.Remove(old);
            pulses[key] = p = new Pulse { At = tick };
        }
        if (tick - p.At >= 1000)
        {
            p.Busy = p.BusyAt(tick);
            p.At = tick;
        }
        p.Busy += bytes;
        if (sent) p.Sent += bytes;
        else p.Received += bytes;
    }

    public (long Sent, long Received, double Busy) PulseOf(string key)
    {
        lock (gate)
            return pulses.TryGetValue(key, out var p) ? (p.Sent, p.Received, p.BusyAt(Environment.TickCount64)) : default;
    }

    public void Save(Store store, bool now = false, DateTime? today = null)
    {
        lock (gate)
        {
            var date = (today ?? DateTime.Now).Date;
            if (!now && date == day && SlotOf(DateTime.UtcNow) == SlotOf(savedAt))
                return;
            // What was counted until now belongs to the day it was counted in.
            store.AddTraffic(day, flows.Select(f => (f.Key, f.Value.Image, f.Value.Sent, f.Value.Received, f.Value.HomeSent, f.Value.HomeReceived)));
            store.AddTimes(SlotOf(savedAt), flows.Keys.Union(touched.Keys).Select(k =>
            {
                var f = flows.GetValueOrDefault(k);
                var t = touched.GetValueOrDefault(k);
                return new Times(k, f?.Image ?? t.Image, f?.Sent ?? 0, f?.Received ?? 0, t.N?[0] ?? 0, t.N?[1] ?? 0, t.N?[2] ?? 0, t.N?[3] ?? 0);
            }).Where(t => t.Any));
            touched.Clear();
            if (Owners.Ready)
            {
                store.AddTalks(day, Talks(flows));
                store.AddSites(day, Sites(flows));
            }
            // Programs that talk to a known AI service, to suggest those that may be an AI tool.
            store.AddAi(day, flows.Values.Where(f => AiWork.MayBeTool(f.Image)).SelectMany(f => f.With
                .Select(w => (Who: AiTools.Service(Names.Known((w.Key.IsIPv4MappedToIPv6 ? w.Key.MapToIPv4() : w.Key).ToString())), N: w.Value.Sent + w.Value.Received))
                .Where(w => w.Who != null).GroupBy(w => w.Who!.Value).Select(g => (f.Image, "service", g.Key.Name + "|" + g.Key.Country, g.Sum(w => w.N)))).ToList());
            own = OwnAddresses();
            flows.Clear();
            day = date;
            savedAt = DateTime.UtcNow;
        }
    }

    /// <summary>The network at home; the same answer as Rules.IsLocalAddress, without making text of every packet's address.</summary>
    public static bool IsHome(IPAddress addr)
    {
        Span<byte> b = stackalloc byte[16];
        if (!addr.TryWriteBytes(b, out var n))
            return false;
        if (n == 16 && addr.IsIPv4MappedToIPv6)
        {
            b[12..].CopyTo(b);
            n = 4;
        }
        if (n == 4)
            return b[0] is 10 or 127 or (>= 224 and <= 239) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 172 && b[1] is >= 16 and <= 31) || b[..4].IndexOfAnyExcept((byte)255) < 0 || b[..4].IndexOfAnyExcept((byte)0) < 0;
        return b[0] is 0xff or 0xfc or 0xfd || (b[0] == 0xfe && b[1] == 0x80) || addr.Equals(IPAddress.IPv6Loopback) || addr.Equals(IPAddress.IPv6Any);
    }

    /// <summary>A program talking to another on this same computer: nothing goes over any network.</summary>
    public static bool IsThisComputer(IPAddress addr) =>
        IPAddress.IsLoopback(addr) || (addr.AddressFamily == AddressFamily.InterNetworkV6 && addr.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(addr.MapToIPv4()));

    public static bool IsThisComputer(string addr) =>
        addr.StartsWith("127.") || addr == "::1" || addr.StartsWith("::ffff:127.", StringComparison.OrdinalIgnoreCase);

    /// <summary>For the window: the companies and the trackers these programs talk to. Kept for a month.</summary>
    public object With(Store store, int days, IEnumerable<string> programs, bool on)
    {
        Save(store, now: true);
        var from = DateTime.Today.AddDays(1 - Math.Clamp(days, 1, KeepTalkDays));
        var keys = programs.ToList();
        var rows = store.Talks(from, keys);
        var sites = store.Sites(from, keys);
        var provider = Provider.Now;
        return new
        {
            On = on, Ready = Owners.Ready, Browser = keys.Any(Browses), From = from.ToString("yyyy-MM-dd"), First = store.TalksFirst(),
            Owners = rows.GroupBy(r => (r.Owner, r.Country)).Select(g => new { g.Key.Owner, g.Key.Country, Sent = g.Sum(r => r.Sent), Received = g.Sum(r => r.Received),
                Provider = provider != null && provider.Name == g.Key.Owner && provider.Country == g.Key.Country,
                Sites = sites.Where(s => s.Owner == g.Key.Owner && s.Country == g.Key.Country).OrderByDescending(s => s.N).Select(s => s.Site).Take(5) })
                .OrderByDescending(o => o.Sent + o.Received).Take(100),
            Trackers = rows.Where(r => r.Tracker.Length > 0).GroupBy(r => r.Tracker).Select(g => new { Name = g.Key, g.First().Owner, Sent = g.Sum(r => r.Sent), Received = g.Sum(r => r.Received) })
                .OrderByDescending(t => t.Sent).Take(200),
        };
    }

    /// <summary>For the window: the companies this computer talked to, each with the programs that did.</summary>
    public object Companies(Store store, int days, bool on)
    {
        Save(store, now: true);
        var from = DateTime.Today.AddDays(1 - Math.Clamp(days, 1, KeepTalkDays));
        var rows = store.TalksByCompany(from);
        var sites = store.SitesByCompany(from).ToLookup(s => (s.Owner, s.Country));
        var images = store.TrafficPrograms(from).ToDictionary(p => (string)p["program"]!, p => p["image"] as string ?? "");
        var provider = Provider.Now;
        return new
        {
            On = on, Ready = Owners.Ready, First = store.TalksFirst(),
            Companies = rows.GroupBy(r => (r.Owner, r.Country)).Select(g => new
            {
                g.Key.Owner, g.Key.Country, Sent = g.Sum(r => r.Sent), Received = g.Sum(r => r.Received),
                Provider = provider != null && provider.Name == g.Key.Owner && provider.Country == g.Key.Country,
                Sites = sites[g.Key].OrderByDescending(s => s.N).Select(s => s.Site).Take(5),
                Programs = g.OrderByDescending(r => r.Sent + r.Received).Take(60).Select(r =>
                {
                    var image = images.GetValueOrDefault(r.Program) is { Length: > 0 } i ? i : r.Program;
                    return new { r.Program, Image = image, Name = image.Length > 0 ? Path.GetFileName(image) : T("непозната програма"), r.Sent, r.Received };
                }),
            }).OrderByDescending(c => c.Sent + c.Received).Take(200),
        };
    }

    /// <summary>
    /// For the window: one day in pieces of five minutes. Each program has its points: which piece (0 is midnight),
    /// sent, received, personal files, secrets, changed, deleted. With the yellow and red signals of that day.
    /// </summary>
    public object Day(Store store, DateTime date)
    {
        Save(store, now: true);
        date = date.Date;
        var (from, to) = (SlotOf(date.ToUniversalTime()), SlotOf(date.AddDays(1).ToUniversalTime()));
        return new
        {
            Date = date.ToString("yyyy-MM-dd"), Minutes = SlotMinutes, First = store.TimesFirst() is { } f ? TimeOf(f).ToString("O") : null,
            Signals = store.SignalsOfDay(date).Where(s => (long)s["severity"]! > 0).Take(500),
            Programs = store.TimesOf(from, to).GroupBy(t => t.What.Program).Select(g => new
            {
                Id = g.Key, g.First().What.Image, Name = g.First().What.Image is { Length: > 0 } image ? Path.GetFileName(image) : T("непозната програма"),
                Points = g.Select(t => new[] { t.Slot - from, t.What.Sent, t.What.Received, t.What.Personal, t.What.Secrets, t.What.Changed, t.What.Deleted }),
            }),
        };
    }

    /// <summary>Internet traffic of today by the hour, for the look with a menu.</summary>
    public (long[] Sent, long[] Received) Hours(Store store)
    {
        var (sent, received) = (new long[24], new long[24]);
        lock (gate)
        {
            foreach (var (slot, s, r) in store.SumsOf(SlotOf(DateTime.Today.ToUniversalTime())))
            {
                sent[TimeOf(slot).Hour] += s;
                received[TimeOf(slot).Hour] += r;
            }
            // And what is not saved yet: a few minutes at most.
            if (savedAt.ToLocalTime().Date == DateTime.Today)
                foreach (var f in flows.Values)
                {
                    sent[savedAt.ToLocalTime().Hour] += f.Sent;
                    received[savedAt.ToLocalTime().Hour] += f.Received;
                }
        }
        return (sent, received);
    }

    public static (DateTime From, DateTime Until)? Period(string? text)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        if (DateTime.TryParseExact(text, "yyyy-MM-dd", c, System.Globalization.DateTimeStyles.None, out var d)) return (d, d.AddDays(1));
        if (DateTime.TryParseExact(text, "yyyy-MM", c, System.Globalization.DateTimeStyles.None, out var m)) return (m, m.AddMonths(1));
        return null;
    }

    /// <summary>For the window: the programs over a period, and the whole (or one program) by day; a year goes by month.</summary>
    public object View(Store store, int days, string? program, string? only = null)
    {
        Save(store, now: true);
        var today = DateTime.Today;
        var from = days switch
        {
            <= 1 => today,
            <= 31 => today.AddDays(1 - days),
            _ => new DateTime(today.Year, today.Month, 1).AddMonths(-11),
        };
        // Only one day ("2026-12-30") or one month ("2026-12") of the period, when a column is pressed.
        var part = Period(only);
        var programs = part is { } p1 ? store.TrafficPrograms(p1.From, p1.Until) : store.TrafficPrograms(from);
        var trackers = store.TrackersByProgram(from);
        foreach (var p in programs)
        {
            p["trackers"] = trackers.GetValueOrDefault((string)p["program"]!);
            p["name"] = p["image"] is string { Length: > 0 } image ? Path.GetFileName(image) : T("непозната програма");
        }
        return new { First = store.TrafficFirst(), From = from.ToString("yyyy-MM-dd"), Months = days > 31, Days = store.TrafficDays(from, days > 31, program), Programs = programs };
    }
}
