using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// Doors programs open on the router (UPnP port forwarding): through one, anyone on the internet can reach a port of a
/// computer at home. The router is asked for its list every ten minutes, and soon after a program talked to that part
/// of it. Only asks; opens and closes nothing. Only the router itself, at its home address, is ever asked. Doors made by
/// hand in the router's own settings are usually not in this list.
/// </summary>
internal sealed class RouterDoors
{
    /// <summary>One door: from the internet to a port of a computer at home.</summary>
    internal sealed record Door(string Router, string Client, int Outside, int Inside, bool Tcp, string Text)
    {
        public string Id => $"{Router}|{Client}|{Outside}|{Inside}|{(Tcp ? "TCP" : "UDP")}";
    }

    /// <summary>Who has a port open, or only spoke with the router just before.</summary>
    internal readonly record struct Owner(int Pid, string Image, bool Sure);

    private static readonly TimeSpan Every = TimeSpan.FromMinutes(10), Soonest = TimeSpan.FromSeconds(30), WhenSilent = TimeSpan.FromMinutes(30);
    // Ports that give control of the computer, its files or its databases.
    private static readonly HashSet<int> Sensitive = new() { 21, 22, 23, 135, 139, 445, 1433, 2375, 3306, 3389, 5432, 5900, 5985, 5986, 6379, 9200, 11211, 27017 };

    private readonly SignalBus bus;
    private readonly Store store;
    private readonly Dictionary<string, (string Control, string Service)> found = new(); // by router
    private DateTime next = DateTime.Now.AddSeconds(45), askedAt;
    private int busy;

    // The place on the router where doors are asked for, so the event stream can notice a program talking to it.
    private static volatile string? controlAt;
    private static long talkedAt;
    private static volatile Tuple<int, string>? talker;

    public RouterDoors(SignalBus bus, Store store) => (this.bus, this.store) = (bus, store);

    /// <summary>Called for traffic at home: cheap, and only remembers.</summary>
    public static void Talked(int pid, string image, string address, int port)
    {
        if (controlAt is not { } at || !at.StartsWith(address, StringComparison.Ordinal) || at.Length <= address.Length || at[address.Length] != '|')
            return;
        // 5351: the other way to ask a router for a door (NAT-PMP, PCP).
        if (port != 5351 && !at.AsSpan(address.Length + 1).SequenceEqual(port.ToString()))
            return;
        talker = Tuple.Create(pid, image);
        Interlocked.Exchange(ref talkedAt, Environment.TickCount64);
    }

    public void Tick(Config config, DateTime now)
    {
        if (config.IsOff("router-door"))
            return;
        var talked = Interlocked.Read(ref talkedAt);
        // Two seconds later, so the door is already in the list.
        var soon = talked != 0 && Environment.TickCount64 - talked > 2000 && now - askedAt > Soonest;
        if (!soon && now < next || Interlocked.Exchange(ref busy, 1) == 1)
            return;
        askedAt = now;
        next = now + Every;
        if (soon)
            Interlocked.CompareExchange(ref talkedAt, 0, talked);
        Task.Run(() =>
        {
            try { Look(soon ? talker : null); }
            catch (Exception e) { bus.Info(T("Рутерът не беше попитан за отворени врати: ") + e.Message); }
            finally { Volatile.Write(ref busy, 0); }
        });
    }

    private void Look(Tuple<int, string>? spoke)
    {
        var answered = false;
        foreach (var net in Networks.Current().Where(n => Rules.IsLocalAddress(n.Gateway)))
        {
            if (Ask(net.Gateway) is not { } doors)
                continue;
            answered = true;
            var mine = Mine(net.Gateway);
            var macs = Native.Neighbours().Where(n => n.Index == net.Index).GroupBy(n => n.Ip).ToDictionary(g => g.Key, g => g.First().Mac);
            Compare(net.Gateway, doors, client => client == mine, door => OwnerOf(door, spoke), Firewall.Of,
                client => macs.GetValueOrDefault(client) is { } mac && DeviceNames.Get(mac) is var d ? d.Given ?? d.Name : null);
        }
        if (!answered)
            next = DateTime.Now + WhenSilent;
    }

    /// <summary>Tells about the doors that were not there the last time the router answered.</summary>
    internal void Compare(string router, IReadOnlyCollection<Door> doors, Func<string, bool> isMine, Func<Door, Owner?> owner, Func<string, int, bool, Reach> reach, Func<string, string?> nameOf)
    {
        var saved = store.GetState("routerDoors") ?? "{}";
        var known = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(saved) ?? new();
        var before = known.GetValueOrDefault(router) ?? new();
        // A program that opens the same port for TCP and UDP opened one door.
        foreach (var same in doors.Where(d => !before.Contains(d.Id)).GroupBy(d => (d.Client, d.Outside, d.Inside)))
            Tell(same.First(), string.Join(" + ", same.Select(d => d.Tcp ? "TCP" : "UDP").Distinct()), isMine(same.Key.Client), owner, reach, nameOf);
        known[router] = doors.Select(d => d.Id).Order(StringComparer.Ordinal).ToList();
        if (known.Count > 20)
            known = new() { [router] = known[router] };
        var json = JsonSerializer.Serialize(known);
        if (json != saved)
            store.SetState("routerDoors", json);
    }

    private void Tell(Door door, string kinds, bool mine, Func<Door, Owner?> owner, Func<string, int, bool, Reach> reach, Func<string, string?> nameOf)
    {
        var note = door.Text.Length > 0 ? T($" В рутера пише: „{door.Text}“.") : "";
        if (!mine)
        {
            var who = nameOf(door.Client) is { } name ? $"{name} ({door.Client})" : door.Client;
            bus.Raise(new Signal
            {
                Kind = "router-door", Severity = Severity.Yellow, Learnable = true,
                Title = T($"Врата от интернет към устройство у дома: {who}"),
                What = T($"Рутерът пуска връзки от интернет на порт {door.Outside} ({kinds}) към порт {door.Inside} на {who}.") + note,
                Why = T("През такава врата всеки от интернет може да стигне до това устройство. Конзоли и камери си я отварят сами."),
                Todo = T("Нормално е за игрова конзола. Ако е камера или устройство, което не познаваш, затвори вратата от настройките на рутера (UPnP или Port forwarding)."),
                Key = $"router-door|{door.Client}|{(door.Text.Length > 0 ? door.Text : door.Inside.ToString())}",
            });
            return;
        }
        var program = owner(door);
        var image = program?.Image ?? "";
        var file = Path.GetFileName(image);
        var sensitive = Sensitive.Contains(door.Inside);
        var stopped = image.Length > 0 && program!.Value.Sure && reach(image, door.Inside, door.Tcp) == Reach.Blocked;
        bus.Raise(new Signal
        {
            Kind = "router-door", Severity = sensitive ? Severity.Red : Severity.Yellow, Learnable = !sensitive,
            Title = sensitive ? T($"Опасна врата от интернет към компютъра ти: порт {door.Inside}")
                : file.Length > 0 ? T($"Врата от интернет към компютъра ти: {file}") : T("Врата от интернет към компютъра ти"),
            What = T($"Рутерът пуска връзки от интернет на порт {door.Outside} ({kinds}) към порт {door.Inside} на този компютър.") + note +
                (file.Length == 0 ? T(" Не се вижда коя програма я е поискала.")
                    : program!.Value.Sure ? T($" На този порт чака {People.Short(image)}.") : T($" Вероятно я е поискала {People.Short(image)}: точно преди това е говорила с рутера.")) +
                (stopped ? T(" Засега защитната стена на Windows спира тези връзки.") : ""),
            Why = sensitive ? T("През този порт се управлява компютърът или се стига до файлове и бази данни. Такива портове се търсят от интернет непрекъснато.")
                : T("Рутерът обикновено не пуска никого отвън. През тази врата всеки от интернет може да стигне до програмата."),
            Todo = sensitive ? T("Ако не си го искал, затвори вратата от настройките на рутера (UPnP или Port forwarding) и спри програмата.")
                : T("Нормално е за игри, торенти и разговори, които ползваш. Ако не познаваш програмата, спри я и затвори вратата от настройките на рутера (UPnP или Port forwarding)."),
            // The same program picks another port at every start; a script or an unknown one is told apart by the port.
            Key = $"router-door|me|{image.ToLowerInvariant()}" + (file.Length == 0 || sensitive || Rules.Interpreters.Contains(file) ? "|" + door.Inside : ""),
            Pid = program?.Pid ?? 0, Process = file, Image = image,
        });
    }

    private static Owner? OwnerOf(Door door, Tuple<int, string>? spoke)
    {
        var pid = (door.Tcp ? Native.Listeners() : Native.UdpPorts()).Where(l => l.Port == door.Inside).Select(l => l.Pid).FirstOrDefault();
        if (pid > 0 && (pid == 4 ? "System" : Native.ImagePath(pid)) is { Length: > 0 } image)
            return new Owner(pid, image, true);
        return spoke != null && spoke.Item2.Length > 0 ? new Owner(spoke.Item1, spoke.Item2, false) : null;
    }

    // --- Asking the router ---------------------------------------------------------------------------------------

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 128 * 1024 };

    /// <summary>The doors, or null when the router does not answer this question (then nothing is concluded).</summary>
    internal List<Door>? Ask(string router)
    {
        if (!found.TryGetValue(router, out var place))
        {
            if (Find(router) is not { } where)
                return null;
            place = found[router] = where;
            controlAt = router + "|" + new Uri(where.Control).Port;
        }
        var doors = new List<Door>();
        for (var i = 0; i < 200; i++)
        {
            string answer;
            bool ok;
            try
            {
                using var ask = new HttpRequestMessage(HttpMethod.Post, place.Control);
                ask.Content = new StringContent($"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:GetGenericPortMappingEntry xmlns:u=\"{place.Service}\"><NewPortMappingIndex>{i}</NewPortMappingIndex></u:GetGenericPortMappingEntry></s:Body></s:Envelope>", Encoding.UTF8);
                ask.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
                ask.Headers.Add("SOAPAction", $"\"{place.Service}#GetGenericPortMappingEntry\"");
                using var reply = Http.Send(ask);
                ok = reply.IsSuccessStatusCode;
                answer = reply.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            catch
            {
                found.Remove(router); // restarted, or the address of its page changed
                return null;
            }
            if (!ok)
            {
                // 713: past the end of the list. Some routers say 714 (no such door) or 402 for the same.
                if (Field(answer, "errorCode") is "713" or "714" or "402")
                    return doors;
                found.Remove(router);
                return null;
            }
            if (Read(router, answer) is { } door)
                doors.Add(door);
        }
        return doors;
    }

    internal static Door? Read(string router, string answer)
    {
        if (!int.TryParse(Field(answer, "NewExternalPort"), out var outside) || !int.TryParse(Field(answer, "NewInternalPort"), out var inside) ||
            !IPAddress.TryParse(Field(answer, "NewInternalClient"), out var client) || Field(answer, "NewEnabled") is "0" or "false")
            return null;
        return new Door(router, client.ToString(), outside, inside, !"UDP".Equals(Field(answer, "NewProtocol"), StringComparison.OrdinalIgnoreCase),
            Safe(Field(answer, "NewPortMappingDescription")));
    }

    /// <summary>Any program can write this text: only plain characters, and short.</summary>
    private static string Safe(string? text)
    {
        var plain = new string((text ?? "").Where(c => char.IsLetterOrDigit(c) || char.IsPunctuation(c) || c == ' ').ToArray()).Trim();
        return plain.Length > 60 ? plain[..60] : plain;
    }

    // Read as plain text on purpose, like the descriptions of other devices.
    private static string? Field(string page, string tag)
    {
        var m = Regex.Match(page, $@"<(?:\w+:)?{tag}(?:\s[^>]*)?>([^<]*)<", RegexOptions.IgnoreCase);
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
    }

    /// <summary>Asks the router where its list is.</summary>
    private static (string Control, string Service)? Find(string router)
    {
        foreach (var page in Pages(router))
        {
            string text;
            try { text = Http.GetStringAsync(page).GetAwaiter().GetResult(); }
            catch { continue; }
            if (Place(router, page, text) is { } place)
                return place;
        }
        return null;
    }

    /// <summary>The address for questions, from the router's description. Must be on the router itself.</summary>
    internal static (string Control, string Service)? Place(string router, string page, string text)
    {
        foreach (Match m in Regex.Matches(text, @"<service>(.*?)</service>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            var service = Field(m.Value, "serviceType") ?? "";
            if (!Regex.IsMatch(service, @"^urn:schemas-upnp-org:service:WAN(IP|PPP)Connection:\d$"))
                continue;
            var start = Field(text, "URLBase") is { Length: > 0 } given ? given : page;
            if (Uri.TryCreate(start, UriKind.Absolute, out var from) && Uri.TryCreate(from, Field(m.Value, "controlURL"), out var control) && control.Scheme == "http" && control.Host == router)
                return (control.AbsoluteUri, service);
        }
        return null;
    }

    private static List<string> Pages(string router)
    {
        var said = new DeviceNames.Said();
        try
        {
            var at = IPAddress.Parse(router);
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Parse(Mine(router)!), 0));
            udp.Client.ReceiveTimeout = 300;
            try { udp.Client.IOControl(unchecked((int)0x9800000C), new byte[4], null); } catch { }
            var start = Environment.TickCount64;
            for (var round = 0; Environment.TickCount64 - start < 3000;)
            {
                if (round < 2 && Environment.TickCount64 - start >= round * 1200)
                {
                    round++;
                    foreach (var what in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2" })
                    {
                        var ask = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {what}\r\n\r\n");
                        udp.Send(ask, ask.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                        udp.Send(ask, ask.Length, new IPEndPoint(at, 1900));
                    }
                }
                try
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    var reply = udp.Receive(ref from);
                    if (from.Address.Equals(at))
                        DeviceNames.Page(said, Encoding.Latin1.GetString(reply), at);
                }
                catch (SocketException) { }
            }
        }
        catch { }
        return said.Pages.ToList();
    }

    /// <summary>This computer's address on the router's network.</summary>
    private static string? Mine(string router)
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(router, 9); // sends nothing, only picks the way
            return ((IPEndPoint)s.LocalEndPoint!).Address.ToString();
        }
        catch { return null; }
    }

    /// <summary>For a look by hand: what the routers answer, without comparing or remembering.</summary>
    public static int Cli()
    {
        foreach (var net in Networks.Current().Where(n => Rules.IsLocalAddress(n.Gateway)))
        {
            var doors = new RouterDoors(null!, null!).Ask(net.Gateway);
            Console.WriteLine(doors == null ? T($"{net.Name}: рутерът не казва кои врати са отворени (UPnP е изключен или не се поддържа)") : T($"{net.Name}: отворени врати: {doors.Count}"));
            foreach (var d in doors ?? new())
                Console.WriteLine($"  {(d.Tcp ? "TCP" : "UDP")} {d.Outside} → {d.Client}:{d.Inside}  {d.Text}");
        }
        return 0;
    }
}
