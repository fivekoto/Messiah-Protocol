using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>The networks this computer is on right now: a name for each (Wi-Fi name or cable), its router and card.</summary>
internal static class Networks
{
    public sealed record Net(string Name, string Gateway, int Index, bool Wifi);

    /// <summary>Windows' own name for each connected network (for Wi-Fi it comes from the network name), by card index.</summary>
    private static Dictionary<int, string> ProfileNames()
    {
        var names = new Dictionary<int, string>();
        try
        {
            using var search = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT Name, InterfaceIndex FROM MSFT_NetConnectionProfile");
            foreach (ManagementObject o in search.Get())
                if (o["InterfaceIndex"] is uint i && o["Name"] is string n)
                    names[(int)i] = n;
        }
        catch { }
        return names;
    }

    public static List<Net> Current()
    {
        var wifi = Native.WifiLinks();
        var profiles = ProfileNames();
        var list = new List<Net>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            var props = nic.GetIPProperties();
            var gw = props.GatewayAddresses.Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            if (gw == null)
                continue;
            int index;
            try { index = props.GetIPv4Properties().Index; } catch { continue; }
            var isWifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            var label = isWifi && wifi.Count > 0 ? wifi[0].Ssid : profiles.GetValueOrDefault(index, nic.Name);
            var name = (isWifi ? "Wi-Fi „" : "кабел „") + label + "“";
            list.Add(new Net(name, gw.ToString(), index, isWifi));
        }
        return list;
    }
}

// --- Router replaced (ARP spoofing) ------------------------------------------------------------------------

internal sealed class GatewayWatcher : Watcher
{
    public GatewayWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "gateway";

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        var neighbours = Native.Neighbours();
        foreach (var net in Networks.Current())
        {
            var here = neighbours.Where(n => n.Index == net.Index).ToList();
            var mac = here.FirstOrDefault(n => n.Ip == net.Gateway).Mac;
            if (mac == null)
                continue;
            look[$"router|{net.Name}|{net.Gateway}"] = mac;
            // Someone answering for the router shows up as a second address with the router's card.
            foreach (var other in here.Where(n => n.Mac == mac && n.Ip != net.Gateway))
                look[$"twin|{net.Name}|{net.Gateway}|{other.Ip}"] = mac;
        }
        return look;
    }

    protected override void Added(string key, string value)
    {
        var parts = key.Split('|');
        if (parts[0] != "twin")
            return;
        Raise(parts[1], T($"Устройството {parts[3]} отговаря с картата на рутера ({value})."), key + "|" + value);
    }

    protected override void Changed(string key, string before, string after)
    {
        var parts = key.Split('|');
        if (parts[0] == "router")
            Raise(parts[1], T($"Рутерът {parts[2]} беше с карта {before}, сега е {after}."), key + "|" + after);
    }

    private void Raise(string net, string what, string key) => Bus.Raise(new Signal
    {
        Kind = "gateway", Severity = Severity.Red,
        Title = T("Някой може да се представя за рутера"),
        What = T($"В мрежата {net}: {what}"),
        Why = T("Така се подслушва цялата мрежа: друго устройство казва „аз съм рутерът“ и трафикът ти минава през него (ARP подмяна)."),
        Todo = T("Ако току-що не си сменял рутера, изключи се от тази мрежа и не влизай в акаунти през нея. В обществена мрежа ползвай мобилни данни."),
        Key = "gateway|" + key,
    });
}

// --- New devices on the local network -----------------------------------------------------------------------

internal sealed class LanWatcher : Watcher
{
    public LanWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "lan";

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        var neighbours = Native.Neighbours();
        var nets = Networks.Current();
        Presence.Tick(nets);
        foreach (var net in nets)
            foreach (var n in neighbours.Where(n => n.Index == net.Index && Rules.IsLocalAddress(n.Ip) && n.Ip != net.Gateway))
                look[$"{net.Name}|{n.Mac}"] = n.Ip;
        // A phone answers only while it is awake: ask now and then, not only while you look at the page.
        DeviceNames.Refresh(look.Select(kv => (kv.Key[(kv.Key.LastIndexOf('|') + 1)..], kv.Value)));
        return look;
    }

    protected override void Added(string key, string value)
    {
        // Devices come and go all day; only the first time ever is news.
        if (!Bus.Store.FirstTime("lan|" + key))
            return;
        var net = key[..key.LastIndexOf('|')];
        var mac = key[(key.LastIndexOf('|') + 1)..];
        var name = DeviceNames.Now(mac, value) ?? "";
        var random = (Convert.ToByte(mac[..2], 16) & 2) != 0;
        Bus.Raise(new Signal
        {
            Kind = "lan-device", Severity = Severity.Yellow, Learnable = true,
            Title = T("Ново устройство в мрежата"),
            What = T($"В {net} се появи {(name.Length > 0 && name != value ? $"„{name}“ " : "")}{value} (карта {mac}") +
                   (random ? T(", сменяща се — обикновено телефон или лаптоп") : "") + ").",
            Why = T("Непознато устройство в домашната мрежа може да е някой, влязъл в Wi-Fi-а ти."),
            Todo = T("Ако е твое или на гост, натисни „Това е нормално“. Ако не го познаваш, смени паролата на Wi-Fi-а."),
            Key = "lan-device|" + key,
        });
    }
}

// --- Fake Wi-Fi (evil twin) -------------------------------------------------------------------------------------

internal sealed class WifiWatcher : Watcher
{
    private sealed class Memory
    {
        public int Best { get; set; }
        public List<string> Points { get; set; } = new();
    }

    public WifiWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "wifi";

    /// <summary>0 open, 1 WEP, 2 WPA, 3 WPA2 or encrypted open (OWE), 4 WPA3.</summary>
    private static int Strength(int auth, int cipher) => auth switch
    {
        1 or 2 => cipher is 1 or 5 or 0x101 ? 1 : 0,
        3 or 4 or 5 => 2,
        6 or 7 or 10 => 3,
        8 or 9 or 11 => 4,
        _ => 2,
    };

    private static readonly string[] StrengthName = { T("без парола (отворена)"), T("WEP (стара, разбиваема)"), "WPA", "WPA2", "WPA3" };

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        var links = Native.WifiLinks();
        if (Native.WifiError != null)
            throw new InvalidOperationException(Native.WifiError);
        foreach (var link in links)
        {
            look[link.Ssid] = $"{link.Bssid}|{Strength(link.Auth, link.Cipher)}";
            // The first time a network is seen it is simply remembered.
            if (Bus.Store.GetState("wifi:" + link.Ssid) == null)
                Save(link.Ssid, new Memory { Best = Strength(link.Auth, link.Cipher), Points = { link.Bssid } });
        }
        return look;
    }

    private void Save(string ssid, Memory m) => Bus.Store.SetState("wifi:" + ssid, JsonSerializer.Serialize(m));

    protected override void Added(string key, string value) => Changed(key, "", value);

    protected override void Changed(string ssid, string before, string after)
    {
        var bssid = after.Split('|')[0];
        var strength = int.Parse(after.Split('|')[1]);
        var memory = JsonSerializer.Deserialize<Memory>(Bus.Store.GetState("wifi:" + ssid) ?? "{}") ?? new Memory();

        if (strength < memory.Best)
            Bus.Raise(new Signal
            {
                Kind = "wifi", Severity = Severity.Red,
                Title = T($"Мрежата „{ssid}“ е по-слабо защитена от обикновено"),
                What = T($"Свърза се с „{ssid}“ през точка {bssid}, която е {StrengthName[strength]}. Тази мрежа досега беше {StrengthName[memory.Best]}."),
                Why = T("Фалшива точка със същото име (evil twin) примамва устройствата и вижда трафика им. Обикновено е по-слабо защитена от истинската."),
                Todo = T("Изключи се от тази мрежа. Не въвеждай пароли, докато си на нея."),
                Key = $"wifi|{ssid}|{bssid}|{strength}",
            });
        else if (!memory.Points.Contains(bssid) && !memory.Points.Any(p => SameMaker(p, bssid)))
            Bus.Raise(new Signal
            {
                Kind = "wifi", Severity = Severity.Yellow, Learnable = true,
                Title = T($"Нова точка за мрежата „{ssid}“"),
                What = T($"Свърза се с „{ssid}“ през точка {bssid}, от друг производител от досегашните ({string.Join(", ", memory.Points.Take(3))})."),
                Why = T("Същото име от различно устройство може да е фалшива точка. Може и да е нов рутер или удължител."),
                Todo = T("Ако си сменил рутера или си на друго място със същото име на мрежата, натисни „Това е нормално“."),
                Key = $"wifi|{ssid}|{bssid}",
            });

        if (!memory.Points.Contains(bssid))
            memory.Points.Add(bssid);
        memory.Best = Math.Max(memory.Best, strength);
        Save(ssid, memory);
    }

    /// <summary>Same maker: the first three bytes match (ignoring the "locally set" bit routers use for extra networks).</summary>
    private static bool SameMaker(string a, string b) =>
        (Convert.ToByte(a[..2], 16) & 0xFD) == (Convert.ToByte(b[..2], 16) & 0xFD) && a[2..8] == b[2..8];
}

// --- Remote Desktop --------------------------------------------------------------------------------------------

internal sealed class RdpWatcher : Watcher
{
    public RdpWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "rdp";

    protected override Dictionary<string, string> Look() =>
        Native.RdpSessions().ToDictionary(s => $"{s.Id}|{s.User}|{s.Client}|{s.Address}", s => "on");

    protected override void Added(string key, string value)
    {
        var p = key.Split('|');
        Bus.Raise(new Signal
        {
            Kind = "rdp", Severity = Severity.Red,
            Title = T("Някой влезе в компютъра отдалечено (Remote Desktop)"),
            What = T($"Потребител {p[1]} влезе от {(p[2].Length > 0 ? T($"компютъра „{p[2]}“ ") : "")}{(p[3].Length > 0 ? p[3] : T("непознат адрес"))}."),
            Why = T("Отдалеченият работен плот дава пълен контрол над компютъра."),
            Todo = T("Ако не си ти или човек, когото си пуснал, изключи сесията, смени паролата си и изключи Remote Desktop от настройките."),
            Key = $"rdp|{p[1]}|{p[2]}",
        });
    }
}

// --- USB and other new devices ------------------------------------------------------------------------------------

internal sealed class DeviceWatcher : Watcher
{
    public DeviceWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "devices";

    /// <summary>A phone, disk or network card that was plugged in: when it first and last was. Left is null while it is here.</summary>
    internal sealed record Plug(string Name, string Kind, DateTime First, DateTime Last, DateTime? Left);

    private const string Memory = "usbDevices";
    private const int MostPlugs = 200;

    internal static Dictionary<string, Plug> Plugs(Store store)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Plug>>(store.GetState(Memory) ?? "{}") ?? new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>Disks built into the computer and keyboards are watched, but they are not "plugged in now".</summary>
    private bool IsPlug(string key) =>
        !key.StartsWith("Keyboard|") && (key.Contains("|USB", StringComparison.OrdinalIgnoreCase) || Bus.Store.HasSeen("device|" + key));

    private void Note(string key, string? name, bool here, DateTime now)
    {
        var all = Plugs(Bus.Store);
        var kind = key[..key.IndexOf('|')] switch { "WPD" => "phone", "Net" => "net", _ => "disk" };
        if (all.TryGetValue(key, out var p))
            all[key] = p with { Name = name ?? p.Name, Last = here && p.Left != null ? now : p.Last, Left = here ? null : now };
        else if (here)
            all[key] = new Plug(name ?? "?", kind, Bus.Store.SeenSince("device|" + key) ?? now, now, null);
        else
            return;
        foreach (var old in all.OrderByDescending(kv => kv.Value.Last).Skip(MostPlugs).Select(kv => kv.Key).ToList())
            all.Remove(old);
        Bus.Store.SetState(Memory, JsonSerializer.Serialize(all));
    }

    private bool noted;

    private static readonly Regex VidPid = new(@"VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase);

    protected override Dictionary<string, string> Look()
    {
        var look = Read();
        if (!noted)
        {
            // What was here before the watching began, or left while Messiah was not running.
            noted = true;
            foreach (var (key, name) in look.Where(kv => IsPlug(kv.Key)))
                Note(key, name, here: true, DateTime.Now);
            foreach (var key in Plugs(Bus.Store).Where(kv => kv.Value.Left == null && !look.ContainsKey(kv.Key)).Select(kv => kv.Key))
                Note(key, null, here: false, DateTime.Now);
        }
        return look;
    }

    /// <summary>For the tests: a made-up list instead of what is plugged in.</summary>
    internal Func<Dictionary<string, string>>? Source;

    private Dictionary<string, string> Read()
    {
        if (Source != null)
            return Source();
        var look = new Dictionary<string, string>();
        using var search = new ManagementObjectSearcher(
            "SELECT PNPDeviceID, Name, PNPClass FROM Win32_PnPEntity WHERE PNPClass='Keyboard' OR PNPClass='DiskDrive' OR PNPClass='WPD' OR PNPClass='Net'");
        foreach (ManagementObject o in search.Get())
        {
            var id = o["PNPDeviceID"] as string ?? "";
            var cls = o["PNPClass"] as string ?? "";
            // A keyboard is the same keyboard in any port; a disk is told apart by its serial number.
            var key = cls == "Keyboard" && VidPid.Match(id) is { Success: true } m ? m.Value.ToUpperInvariant() : id;
            if (cls == "Net" && !id.StartsWith("USB", StringComparison.OrdinalIgnoreCase))
                continue; // only network cards that were plugged in
            if (id.StartsWith(@"SWD\WPDBUSENUM", StringComparison.OrdinalIgnoreCase))
                continue; // the same USB stick a second time, as a "portable device"
            look[$"{cls}|{key}"] = o["Name"] as string ?? id;
        }
        return look;
    }

    protected override void Added(string key, string name)
    {
        var before = Bus.Store.SeenSince("device|" + key);
        if (!Bus.Store.FirstTime("device|" + key))
        {
            if (IsPlug(key))
                CameBack(key, name, before);
            return;
        }
        if (IsPlug(key))
            Note(key, name, here: true, DateTime.Now);
        var cls = key[..key.IndexOf('|')];
        var keyboard = cls == "Keyboard";
        Bus.Raise(new Signal
        {
            Kind = "usb", Severity = Severity.Yellow, Learnable = !keyboard,
            Title = keyboard ? T("Включена е нова клавиатура") : cls == "Net" ? T("Включена е нова мрежова карта") : T("Включено е ново устройство за данни"),
            What = T($"{name} се появи за първи път на този компютър."),
            Why = keyboard
                ? T("Някои флашки се представят за клавиатура и за секунди „написват“ команди (BadUSB).")
                : cls == "Net"
                    ? T("Нова мрежова карта (USB модем, адаптер) може да отвори път към интернет покрай рутера и защитната стена.")
                    : T("През флашка и телефон влизат зловредни файлове и излизат данни."),
            Todo = keyboard
                ? T("Ако току-що си включил клавиатура или мишка с клавиши, всичко е наред. Ако си включил флашка, извади я веднага.")
                : T("Ако е твое, натисни „Това е нормално“. Не отваряй файлове от непозната флашка."),
            Key = "usb|" + key,
        });
    }

    protected override void Removed(string key, string before)
    {
        if (IsPlug(key))
            Note(key, null, here: false, DateTime.Now);
    }

    /// <summary>A device you know, plugged in again: for the history only.</summary>
    private void CameBack(string key, string name, DateTime? first)
    {
        // A phone leaves and comes back for a moment when it is unlocked, and everything does when the computer wakes up.
        var brief = Plugs(Bus.Store).TryGetValue(key, out var p) && (p.Left == null || DateTime.Now - p.Left < TimeSpan.FromMinutes(1));
        Note(key, name, here: true, DateTime.Now);
        if (brief)
            return;
        Bus.Raise(new Signal
        {
            Kind = "usb", Severity = Severity.Gray, Learnable = false,
            Title = T($"Включено е познато устройство: {name}"),
            What = T($"{name} беше включено в компютъра. Първо появяване: {first?.ToString("dd.MM.yyyy") ?? "?"}."),
            Why = T("През флашка и телефон влизат зловредни файлове и излизат данни."),
            Todo = T("Нищо, ако ти си го включил. Ако не си, виж кой е бил на компютъра."),
            Key = "usb-again|" + key,
        });
    }
}
