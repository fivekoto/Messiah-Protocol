using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Messiah.Core;

/// <summary>
/// A part of Windows that Messiah compares with its last look. The last look is stored, so changes
/// made while Messiah was not running are caught at the next start. The very first look only remembers.
/// </summary>
internal abstract class Watcher
{
    protected readonly SignalBus Bus;
    private string? lastError;
    /// <summary>Why the last look failed, or null when it worked.</summary>
    public string? Error => lastError;
    protected Watcher(SignalBus bus) => Bus = bus;

    public abstract string Name { get; }
    protected abstract Dictionary<string, string> Look();
    protected abstract void Added(string key, string value);
    protected virtual void Changed(string key, string before, string after) { }
    protected virtual void Removed(string key, string before) { }

    /// <summary>Raised when what a look holds changes meaning: the first look of a new form only remembers,
    /// so an update of Messiah does not report every entry as changed.</summary>
    protected virtual int Form => 1;
    /// <summary>Keep what was seen once even after it goes away, so coming back is not news
    /// (a port Windows opens and closes every hour).</summary>
    protected virtual bool Remember => false;
    /// <summary>The last look could not see this entry: it belongs to a person who is not signed in, so Windows has not
    /// loaded their settings (after a restart the guard starts before anyone signs in). It is kept as it was and
    /// compared again once it can be read.</summary>
    protected virtual bool OutOfSight(string key) => false;
    private string StateKey => "look:" + Name + (Form > 1 ? ":" + Form : "");

    /// <summary>One look without comparing or storing (self-check).</summary>
    public Dictionary<string, string> Peek() => Look();

    public void Tick(Store store)
    {
        Dictionary<string, string> now;
        try { now = Look(); }
        catch (Exception ex)
        {
            if (ex.Message != lastError)
                Bus.Info(T($"{Name} не може да бъде прочетен: {ex.Message}"));
            lastError = ex.Message;
            return;
        }
        lastError = null;

        // Long values (firewall rules, task commands) are remembered by a short hash, so the stored look stays small.
        var compact = now.ToDictionary(kv => kv.Key, kv => Compact(kv.Value));
        if (last == null)
        {
            lastSaved = store.GetState(StateKey);
            last = lastSaved == null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(lastSaved);
            goneSaved = store.GetState(GoneKey) ?? "";
            if (goneSaved.Length > 0)
                gone = JsonSerializer.Deserialize<Dictionary<string, string>>(goneSaved) ?? new();
        }
        if (last != null)
        {
            foreach (var (k, v) in now)
            {
                try
                {
                    if (!last.TryGetValue(k, out var old))
                    {
                        if (gone.TryGetValue(k, out var was) && was == compact[k] && Bus.Upgrade.Active(DateTime.Now))
                            Bus.Upgrade.CameBack(DateTime.Now);
                        else
                            Added(k, v);
                    }
                    else if (old != compact[k])
                        Changed(k, old, v);
                }
                catch (Exception ex) { Bus.Info($"{Name}: {ex.Message}"); }
            }
            foreach (var (k, v) in last)
                if (!now.ContainsKey(k))
                {
                    if (Remember || OutOfSight(k))
                        compact[k] = v;
                    else
                    {
                        // During a Windows upgrade things go away and come back: remember what they were.
                        if (Bus.Upgrade.Active(DateTime.Now))
                            gone[k] = v;
                        Removed(k, v);
                    }
                }
        }
        if (gone.Count > 0 && !Bus.Upgrade.Active(DateTime.Now))
            gone.Clear();
        var goneJson = gone.Count == 0 ? "" : JsonSerializer.Serialize(gone);
        if (goneJson != goneSaved)
        {
            store.SetState(GoneKey, goneJson);
            goneSaved = goneJson;
        }
        last = compact;
        var json = JsonSerializer.Serialize(compact);
        if (json != lastSaved)
        {
            store.SetState(StateKey, json);
            lastSaved = json;
        }
    }

    private Dictionary<string, string>? last;
    private Dictionary<string, string> gone = new();
    private string goneSaved = "";
    private string GoneKey => "gone:" + Name;
    private string? lastSaved;

    private static string Compact(string value) =>
        value.Length <= 64 ? value : "#" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    protected static string ExpandFor(string text) => Environment.ExpandEnvironmentVariables(text);
}

// --- Start with Windows ------------------------------------------------------------------------------

internal sealed class AutorunWatcher : Watcher
{
    private static readonly string[] RunKeys =
    {
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
        @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run",
    };

    private static readonly HashSet<string> ProtectionServices = new(StringComparer.OrdinalIgnoreCase)
        { "WinDefend", "WdNisSvc", "Sense", "wscsvc", "mpssvc", "SecurityHealthService", "BFE" };

    public AutorunWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "autorun";
    // 2: tasks by what they run (not when the file was written), services without version folders.
    protected override int Form => 2;

    /// <summary>People whose own start-up entries could not be read in the last look.</summary>
    private readonly HashSet<string> unread = new(StringComparer.OrdinalIgnoreCase);
    protected override bool OutOfSight(string key) => IsOf(unread, key);

    internal static bool IsOf(HashSet<string> sids, string key) =>
        key.StartsWith("run|", StringComparison.Ordinal) && key.IndexOf('\\') is > 4 and var end && sids.Contains(key[4..end]);

    /// <summary>False when the person's settings are not loaded, or went away while they were read.</summary>
    internal static bool ReadPerson(UserProfile person, Dictionary<string, string> look)
    {
        if (person.Hive == null)
            return false;
        var all = true;
        foreach (var path in RunKeys)
            all &= ReadValues(person.Hive, path, $"run|{person.Sid}\\{path}|", look);
        return all;
    }

    /// <summary>The command of each task file, read again only when the file is written.</summary>
    private readonly Dictionary<string, (long Written, string Command)> taskCommands = new(StringComparer.OrdinalIgnoreCase);

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        unread.Clear();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            foreach (var path in RunKeys)
                ReadValues(hklm, path, $"run|HKLM\\{path}|", look);
            using var winlogon = TryOpen(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon");
            foreach (var name in new[] { "Shell", "Userinit" })
                if (winlogon?.GetValue(name) is string v)
                    look[$"winlogon|{name}"] = v;
            using var ifeo = TryOpen(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options");
            foreach (var exe in ifeo?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var k = TryOpen(ifeo!, exe);
                if (k?.GetValue("Debugger") is string dbg)
                    look[$"ifeo|{exe}"] = dbg;
            }
        }
        foreach (var person in People.Profiles)
        {
            if (!ReadPerson(person, look))
                unread.Add(person.Sid);
            AddFolder(Path.Combine(person.Home, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup"), look);
        }
        AddFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Microsoft\Windows\Start Menu\Programs\Startup"), look);

        var tasks = Path.Combine(Environment.SystemDirectory, "Tasks");
        try
        {
            // Windows rewrites some tasks every time it plans the next run; only a new command is news.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(tasks, "*", SearchOption.AllDirectories))
            {
                seen.Add(file);
                var written = File.GetLastWriteTimeUtc(file).Ticks;
                if (!taskCommands.TryGetValue(file, out var known) || known.Written != written)
                    taskCommands[file] = known = (written, TaskCommand(file));
                look["task|" + file[(tasks.Length + 1)..]] = known.Command;
            }
            foreach (var gone in taskCommands.Keys.Where(k => !seen.Contains(k)).ToList())
                taskCommands.Remove(gone);
        }
        catch { }

        foreach (var (name, command) in WmiStart.Look())
            look["wmi|" + name] = command;

        using var services = TryOpen(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services");
        foreach (var name in services?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            using var s = TryOpen(services!, name);
            if (s?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string image)
                continue;
            if (IsUserCopy(services!, name, image))
                continue;
            var start = s.GetValue("Start") is int st ? st : -1;
            // An update that only moves the program to a new version folder is the same service.
            look[$"service|{name}"] = Rules.Stable(image);
            if (ProtectionServices.Contains(name))
                look[$"service-start|{name}"] = start.ToString();
        }
        return look;
    }

    private static readonly Regex UserCopy = new(@"^(.+)_[0-9a-f]{4,16}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Windows makes a copy of some services for each signed-in person (CDPUserSvc_5b3094), under a new name
    /// now and then. The copy that runs the same as its original is not another service.</summary>
    private static bool IsUserCopy(RegistryKey services, string name, string image)
    {
        if (UserCopy.Match(name) is not { Success: true } m)
            return false;
        using var original = TryOpen(services, m.Groups[1].Value);
        return original?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string same &&
               RunsTheSame(same, image) && Rules.IsWindows(ExpandFor(image));
    }

    /// <summary>The original says %SystemRoot%\system32\svchost.exe, its copy C:\WINDOWS\system32\svchost.exe.</summary>
    internal static bool RunsTheSame(string original, string copy) =>
        ExpandFor(original).Equals(ExpandFor(copy), StringComparison.OrdinalIgnoreCase);

    private static bool ReadValues(RegistryKey root, string path, string prefix, Dictionary<string, string> look)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            foreach (var name in key?.GetValueNames() ?? Array.Empty<string>())
                if (key!.GetValue(name) is string v)
                    look[prefix + name] = v;
            return true;
        }
        catch { return false; /* one locked key must not hide the rest */ }
    }

    internal static RegistryKey? TryOpen(RegistryKey root, string path)
    {
        try { return root.OpenSubKey(path); } catch { return null; }
    }

    private static void AddFolder(string dir, Dictionary<string, string> look)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
                if (!file.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    look["startup|" + file] = File.GetLastWriteTimeUtc(file).Ticks.ToString();
        }
        catch { }
    }

    // "Do not start" turns a task off without changing what it runs, so it is not reported back as news.
    protected override void Added(string key, string value) => Report(key, value, isNew: true);
    protected override void Changed(string key, string before, string after) => Report(key, after, isNew: false, before);

    private void Report(string key, string value, bool isNew, string? before = null)
    {
        var kind = key[..key.IndexOf('|')];
        var name = key[(key.IndexOf('|') + 1)..];

        if (kind == "service-start")
        {
            if (value == "4")
                Bus.Raise(Make(Severity.Red, false, T($"Защитна услуга е изключена: {name}"),
                    T($"Услугата {name} е настроена да не тръгва (беше {before})."),
                    T("Тази услуга е част от защитата на Windows. Изключването ѝ е типично за зловредни програми."),
                    T("Ако не си го направил ти, пусни я отново от Услуги и провери компютъра."), key + "|" + value));
            return;
        }

        string command, where;
        switch (kind)
        {
            case "task":
                command = TaskCommand(Path.Combine(Environment.SystemDirectory, "Tasks", name));
                where = T("планирана задача ") + name;
                break;
            case "startup":
                command = name;
                where = T("папката Startup");
                break;
            case "service":
                command = ServiceImage(name) ?? value;
                where = T("услуга ") + name;
                break;
            case "winlogon":
                command = value;
                where = "Winlogon " + name;
                break;
            case "ifeo":
                command = value;
                where = T($"подмяна на {name} (Image File Execution Options)");
                break;
            case "wmi":
                command = value;
                where = T("скрита команда при събитие (WMI) ") + name;
                break;
            default:
                command = value;
                where = T("регистъра (") + name[..name.LastIndexOf('|')].Replace("|", "") + ")";
                break;
        }
        if (kind == "task" && command.Length == 0)
            return;

        if (kind == "winlogon" && IsDefault(name, value))
            return; // back to what Windows itself puts there
        var expanded = ExpandFor(command);
        var deep = kind is "ifeo" or "winlogon" or "wmi";
        var risky = deep || Rules.IsUserWritable(expanded) ||
                    Rules.DangerousCommand(expanded) != null ||
                    Rules.Interpreters.Any(i => expanded.Contains(i, StringComparison.OrdinalIgnoreCase));
        var label = kind switch
        {
            "service" => isNew ? T("Нова услуга") : T("Променена услуга"),
            "task" => isNew ? T("Нова планирана задача") : T("Променена планирана задача"),
            _ => isNew ? T("Нов запис за старт с Windows") : T("Променен запис за старт с Windows"),
        };
        Bus.Raise(Make(risky ? Severity.Red : Severity.Yellow, learnable: !risky,
            label + (deep ? T(" на скрито място") : risky ? T(" от рискова папка") : ""),
            T($"В {where}: {Rules.Cut(People.Short(command), 260)}"),
            T("Програмите, които тръгват сами с Windows, работят всеки път, без да ги пускаш. Така се закрепват и зловредните."),
            risky ? T("Ако не си инсталирал нещо току-що, премахни записа и провери програмата.")
                  : T("Ако току-що си инсталирал програма, това е нормално. Ако не — провери какво е."),
            $"{kind}|{name}|{value}"));
    }

    internal static bool IsDefault(string name, string value)
    {
        var v = ExpandFor(value).Trim().TrimEnd(',').Trim();
        return name == "Shell" ? v.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)
            : name == "Userinit" && v.Equals(Path.Combine(Environment.SystemDirectory, "userinit.exe"), StringComparison.OrdinalIgnoreCase);
    }

    private static string? ServiceImage(string name)
    {
        using var s = TryOpen(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\" + name);
        return s?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    internal static string TaskCommand(string file)
    {
        try
        {
            var xml = XDocument.Load(file);
            var exec = xml.Descendants().Where(e => e.Name.LocalName == "Exec").ToList();
            return string.Join("; ", exec.Select(e =>
                (e.Elements().FirstOrDefault(x => x.Name.LocalName == "Command")?.Value ?? "") + " " +
                (e.Elements().FirstOrDefault(x => x.Name.LocalName == "Arguments")?.Value ?? ""))).Trim();
        }
        catch { return ""; }
    }

    private static Signal Make(Severity sev, bool learnable, string title, string what, string why, string todo, string key) => new()
    {
        Kind = "autorun", Severity = sev, Learnable = learnable,
        Title = title, What = what, Why = why, Todo = todo, Key = "autorun|" + key,
    };
}

// --- Windows Defender --------------------------------------------------------------------------------

internal sealed class DefenderWatcher : Watcher
{
    public DefenderWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "defender";

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Defender");
        using (var status = new ManagementObjectSearcher(scope,
                   new ObjectQuery("SELECT AntivirusEnabled, RealTimeProtectionEnabled, IsTamperProtected FROM MSFT_MpComputerStatus")))
        {
            foreach (ManagementObject o in status.Get())
            {
                look["status|антивирусът"] = Convert.ToString(o["AntivirusEnabled"]) ?? "";
                look["status|защитата в реално време"] = Convert.ToString(o["RealTimeProtectionEnabled"]) ?? "";
                look["status|защитата срещу промени"] = Convert.ToString(o["IsTamperProtected"]) ?? "";
            }
        }
        using (var prefs = new ManagementObjectSearcher(scope,
                   new ObjectQuery("SELECT ExclusionPath, ExclusionExtension, ExclusionProcess, ExclusionIpAddress FROM MSFT_MpPreference")))
        {
            foreach (ManagementObject o in prefs.Get())
                foreach (var (prop, label) in new[] { ("ExclusionPath", "папка"), ("ExclusionExtension", "вид файл"), ("ExclusionProcess", "програма"), ("ExclusionIpAddress", "адрес") })
                    if (o[prop] is string[] items)
                        foreach (var item in items)
                            if (!item.StartsWith("N/A", StringComparison.OrdinalIgnoreCase))
                                look[$"exclusion|{label}|{item}"] = "1";
        }
        return look;
    }

    protected override void Added(string key, string value)
    {
        if (!key.StartsWith("exclusion|"))
            return;
        var parts = key.Split('|', 3);
        Bus.Raise(new Signal
        {
            Kind = "defender", Severity = Severity.Red,
            Title = T("Ново изключение в Windows Defender"),
            What = T($"Defender вече не проверява: {parts[1]} {People.Short(parts[2])}."),
            Why = T("Зловредните програми си добавят изключение, за да не бъдат хванати."),
            Todo = T("Ако не си го добавил ти, махни го от Защита на Windows → Изключения."),
            Key = "defender|" + key,
        });
    }

    protected override void Changed(string key, string before, string after)
    {
        if (!key.StartsWith("status|") || !before.Equals("True", StringComparison.OrdinalIgnoreCase) || after.Equals("True", StringComparison.OrdinalIgnoreCase))
            return;
        var what = key[7..];
        Bus.Raise(new Signal
        {
            Kind = "defender", Severity = Severity.Red,
            Title = T($"Windows Defender: {what} е изключен{(what.StartsWith("защитата") ? "а" : "")}"),
            What = T($"В Defender {what} вече не работи."),
            Why = T("Без нея компютърът е без антивирусна защита."),
            Todo = T("Включи я отново от Защита на Windows. Ако се изключва сама, провери компютъра."),
            Key = "defender|" + key + "|" + after,
        });
    }
}

// --- Firewall -----------------------------------------------------------------------------------------

internal sealed class FirewallWatcher : Watcher
{
    private const string Policy = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
    public FirewallWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "firewall";

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        foreach (var (profile, label) in new[] { ("DomainProfile", "домейн"), ("StandardProfile", "частна мрежа"), ("PublicProfile", "обществена мрежа") })
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"{Policy}\{profile}");
            look[$"profile|{label}"] = Convert.ToString(k?.GetValue("EnableFirewall") ?? 1) ?? "1";
        }
        using var rules = Registry.LocalMachine.OpenSubKey($@"{Policy}\FirewallRules");
        foreach (var name in rules?.GetValueNames() ?? Array.Empty<string>())
        {
            if (rules!.GetValue(name) is not string data)
                continue;
            if (data.Contains("|Action=Allow|", StringComparison.OrdinalIgnoreCase) &&
                data.Contains("|Dir=In|", StringComparison.OrdinalIgnoreCase) &&
                data.Contains("|Active=TRUE|", StringComparison.OrdinalIgnoreCase) &&
                !data.Contains("|Name=Messiah ", StringComparison.OrdinalIgnoreCase))
                look["rule|" + name] = data;
        }
        return look;
    }

    private static string Field(string data, string name)
    {
        var m = Regex.Match(data, @"\|" + name + @"=([^|]*)\|", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : "";
    }

    protected override void Added(string key, string value)
    {
        if (!key.StartsWith("rule|"))
            return;
        var app = Field(value, "App");
        var name = Field(value, "Name");
        var port = Field(value, "LPort");
        Bus.Raise(new Signal
        {
            Kind = "firewall", Severity = Severity.Yellow, Learnable = true,
            Title = T("Ново разрешение за входящи връзки"),
            What = T($"Защитната стена вече пуска връзки отвън към {(app.Length > 0 ? People.Short(ExpandFor(app)) : T("всяка програма"))}") +
                   (port.Length > 0 ? T($" на порт {port}") : "") + (name.Length > 0 ? T($" (правило „{name}“).") : "."),
            Why = T("Всяко такова правило е врата към компютъра. Зловредните програми си отварят такива врати."),
            Todo = T("Ако току-що си инсталирал тази програма (игра, споделяне на файлове), това е нормално. Ако не — изтрий правилото."),
            Key = "firewall|" + Path.GetFileName(app).ToLowerInvariant() + "|" + port,
        });
    }

    protected override void Changed(string key, string before, string after)
    {
        if (key.StartsWith("profile|") && before != "0" && after == "0")
            Bus.Raise(new Signal
            {
                Kind = "firewall", Severity = Severity.Red,
                Title = T("Защитната стена е изключена"),
                What = T($"Защитната стена на Windows за {key[8..]} е изключена."),
                Why = T("Без нея всяка програма може да приема връзки отвън."),
                Todo = T("Включи я отново от Защита на Windows → Защитна стена."),
                Key = "firewall|" + key + "|off",
            });
        else if (key.StartsWith("rule|"))
            Added(key, after);
    }
}

// --- Proxy ----------------------------------------------------------------------------------------------

internal sealed class ProxyWatcher : Watcher
{
    public ProxyWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "proxy";
    private readonly HashSet<string> unread = new();
    protected override bool OutOfSight(string key) => key.StartsWith("user|", StringComparison.Ordinal) && unread.Contains(key[5..]);

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        unread.Clear();
        foreach (var person in People.Profiles)
        {
            if (person.Hive == null)
                unread.Add(person.Sid);
            using var k = person.Hive?.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (k == null)
                continue;
            var on = Convert.ToString(k.GetValue("ProxyEnable") ?? 0) == "1";
            look[$"user|{person.Sid}"] = (on ? (k.GetValue("ProxyServer") as string ?? "") : "") + "|" + (k.GetValue("AutoConfigURL") as string ?? "");
        }
        using var w = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\Connections");
        if (w?.GetValue("WinHttpSettings") is byte[] bytes)
            look["winhttp"] = Convert.ToHexString(bytes);
        return look;
    }

    protected override void Added(string key, string value) => Changed(key, "|", value);

    protected override void Changed(string key, string before, string after)
    {
        if (key == "winhttp")
        {
            Bus.Raise(new Signal
            {
                Kind = "proxy", Severity = Severity.Red,
                Title = T("Сменен е проксито на системата (WinHTTP)"),
                What = T("Настройката, през която минават услугите на Windows към интернет, е сменена."),
                Why = T("През прокси някой може да вижда и променя трафика на компютъра."),
                Todo = T("Ако не си го направил ти (или фирмата ти), провери с „netsh winhttp show proxy“ и го върни."),
                Key = "proxy|winhttp|" + after,
            });
            return;
        }
        var parts = after.Split('|');
        var server = parts[0];
        var pac = parts.Length > 1 ? parts[1] : "";
        if (server.Length == 0 && pac.Length == 0)
            return;
        Bus.Raise(new Signal
        {
            Kind = "proxy", Severity = Severity.Red,
            Title = T("Включено е прокси"),
            What = server.Length > 0 ? T($"Трафикът от браузъра минава през {server}.") : T($"Браузърът взима настройки за прокси от {pac}."),
            Why = T("През прокси някой може да вижда и променя какво отваряш, включително пароли на сайтове без защита."),
            Todo = T("Ако не си го включил ти, изключи го от Настройки → Мрежа и интернет → Прокси."),
            Key = "proxy|" + after,
        });
    }
}

// --- DNS ---------------------------------------------------------------------------------------------------

internal sealed class DnsWatcher : Watcher
{
    private static readonly HashSet<string> Known = new()
    {
        "8.8.8.8", "8.8.4.4", "1.1.1.1", "1.0.0.1", "9.9.9.9", "149.112.112.112", "208.67.222.222", "208.67.220.220",
        "94.140.14.14", "94.140.15.15", "76.76.2.0", "76.76.10.0", "185.228.168.9", "185.228.169.9",
        "2001:4860:4860::8888", "2001:4860:4860::8844", "2606:4700:4700::1111", "2606:4700:4700::1001", "2620:fe::fe",
    };

    public DnsWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "dns";

    // 2: each server once, without the number Windows gives the network card (fe80::1%12).
    protected override int Form => 2;
    // Wi-Fi that went away and came back with the same servers is not news.
    protected override bool Remember => true;

    /// <summary>What a network had before some of it went missing. After a reconnect the servers come one by one.</summary>
    private readonly Dictionary<string, string> had = new();
    private HashSet<string> routers = new();

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        var gateways = new HashSet<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            var ip = nic.GetIPProperties();
            foreach (var g in ip.GatewayAddresses)
                gateways.Add(Plain(g.Address));
            var servers = Servers(ip.DnsAddresses
                .Where(a => !a.IsIPv6SiteLocal && !a.ToString().StartsWith("fec0:", StringComparison.OrdinalIgnoreCase)));
            if (servers.Length > 0)
                look[nic.Name] = servers;
        }
        routers = gateways;
        return look;
    }

    private static string Plain(System.Net.IPAddress a) =>
        a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? new System.Net.IPAddress(a.GetAddressBytes()).ToString() : a.ToString();

    /// <summary>The servers in one line that stays the same whatever order Windows lists them in, and how many times.</summary>
    internal static string Servers(IEnumerable<System.Net.IPAddress> addresses) =>
        string.Join(", ", addresses.Select(Plain).Distinct().OrderBy(a => a, StringComparer.Ordinal));

    /// <summary>The servers that were not there before. A server that only went missing is not a new one.</summary>
    internal List<string> New(string network, string before, string after)
    {
        var known = had.GetValueOrDefault(network) ?? before;
        var fresh = after.Split(", ").Except(known.Split(", ")).ToList();
        if (fresh.Count == 0)
            had[network] = known;
        else
            had.Remove(network);
        return fresh;
    }

    private string Describe(string servers) => string.Join("\n", servers.Split(", ").Select(s => "• " + s + " – " +
        (routers.Contains(s) ? T("твоят рутер") : Rules.IsLocalAddress(s) ? T("устройство в твоята мрежа")
            : Known.Contains(s) ? T("известен обществен DNS") : T("непознат сървър в интернет"))));

    protected override void Added(string key, string value) => Changed(key, "", value);

    protected override void Changed(string key, string before, string after)
    {
        if (before.StartsWith('#'))
            before = ""; // a very long list is remembered only as a mark
        var old = had.GetValueOrDefault(key) ?? before;
        var fresh = New(key, before, after);
        if (fresh.Count == 0)
            return;
        var strange = fresh.Any(s => !Known.Contains(s) && !Rules.IsLocalAddress(s));
        Bus.Raise(new Signal
        {
            Kind = "dns", Severity = strange ? Severity.Red : Severity.Yellow, Learnable = !strange,
            Title = strange ? T("DNS сочи към непознат сървър") : T("Сменен DNS"),
            What = T($"Мрежата „{key}“ вече пита друг сървър къде се намират сайтовете.") +
                   T("\nСега:\n") + Describe(after) + (old.Length > 0 ? T("\nПреди:\n") + Describe(old) : ""),
            Why = T("DNS е указателят на интернет: казва на компютъра адреса на всеки сайт. Подменен DNS може да те прати на фалшив сайт."),
            Todo = strange
                ? T("Ако не си го задал ти, върни автоматичния DNS от настройките на мрежата и провери рутера.")
                : T("Ако току-що си сменил мрежата или рутера, всичко е наред. Ако не си, провери настройките на рутера."),
            Key = "dns|" + after,
        });
    }
}

// --- hosts ----------------------------------------------------------------------------------------------------

internal sealed class HostsWatcher : Watcher
{
    private static readonly string File = Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");
    public HostsWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "hosts";

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        foreach (var raw in System.IO.File.ReadAllLines(File))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length > 0)
                look[Regex.Replace(line, @"\s+", " ")] = "1";
        }
        return look;
    }

    protected override void Added(string key, string value)
    {
        var parts = key.Split(' ');
        Bus.Raise(new Signal
        {
            Kind = "hosts", Severity = Severity.Red,
            Title = T("Нов ред във файла hosts"),
            What = parts.Length > 1 ? T($"{string.Join(", ", parts.Skip(1))} вече води към {parts[0]}.") : key,
            Why = T("Файлът hosts решава накъде водят имената на сайтовете, преди всичко останало. Така се подменят банки и пощи."),
            Todo = T("Ако не си го добавил ти, изтрий реда от C:\\Windows\\System32\\drivers\\etc\\hosts."),
            Key = "hosts|" + key,
        });
    }
}

// --- Ports open to the network ------------------------------------------------------------------------------

internal sealed class ListenWatcher : Watcher
{
    public ListenWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "listen";
    protected override bool Remember => true;

    protected override Dictionary<string, string> Look()
    {
        var look = new Dictionary<string, string>();
        foreach (var (port, pid, _) in Native.Listeners())
        {
            var image = pid == 4 ? "System" : Native.ImagePath(pid);
            if (image.Length == 0)
                continue;
            // Windows hands out high ports at random; the program is what matters there, not the number.
            var portKey = port < 49152 ? port.ToString() : "динамичен";
            look[$"{image.ToLowerInvariant()}|{portKey}"] = image;
        }
        return look;
    }

    protected override void Added(string key, string value)
    {
        var port = key[(key.LastIndexOf('|') + 1)..];
        var ports = int.TryParse(port, out var one) ? new List<int> { one }
            : Native.Listeners().Where(l => l.Port >= 49152 && (l.Pid == 4 ? "System" : Native.ImagePath(l.Pid)).Equals(value, StringComparison.OrdinalIgnoreCase)).Select(l => l.Port).Distinct().ToList();
        var reach = ports.Select(p => Firewall.Of(value, p)).DefaultIfEmpty(Reach.Unknown).Max();
        Bus.Raise(Tell(key, value, port, reach));
    }

    internal static Signal Tell(string key, string value, string port, Reach reach)
    {
        var stopped = reach == Reach.Blocked;
        return new Signal
        {
            // Nobody can come in, so it is only for the history. If a rule lets it in later, that is told as a new rule.
            Kind = "listen", Severity = stopped ? Severity.Gray : Severity.Yellow, Learnable = !stopped,
            Title = stopped ? T($"{Path.GetFileName(value)} отвори порт, но стената го спира") : T($"{Path.GetFileName(value)} чака връзки от мрежата"),
            What = T($"{People.Short(value)} отвори вход {(port == "динамичен" ? T("на случаен порт") : T("на порт ") + port)} за други компютри.") + reach switch
            {
                Reach.Open => T(" Защитната стена на Windows го пуска: достъпен е за другите устройства в мрежата, в която си сега."),
                Reach.Elsewhere => T(" В мрежата, в която си сега, защитната стена на Windows го спира, но в друг вид мрежа (частна или обществена) ще го пусне."),
                Reach.Blocked => T(" Защитната стена на Windows го спира: другите устройства не могат да се свържат."),
                _ => "",
            },
            Why = T("Програма, която слуша отвън, може да бъде управлявана от друг компютър."),
            Todo = stopped ? T("Нищо.") : T("Нормално е за игри, споделяне и програми за отдалечена работа, които познаваш. Ако не я познаваш, спри я."),
            // Apart, so that "this is normal" for a stopped port does not silence it once it is let in.
            Key = (stopped ? "listen|stopped|" : "listen|") + key,
            Process = Path.GetFileName(value), Image = value,
        };
    }
}

// --- Camera and microphone -------------------------------------------------------------------------------------

internal sealed class CameraWatcher : Watcher
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";
    // Newer Windows 11 keeps camera and microphone use here (readable only by SYSTEM, which the guard is);
    // the registry values above then stay as they were the day it switched.
    private const string Db = @"C:\ProgramData\Microsoft\Windows\CapabilityAccessManager\CapabilityAccessManager.db";

    private readonly Dictionary<string, string> seen = new();
    private readonly Dictionary<string, long> lastId = new();
    private DateTime dbStamp;
    // Uses that started before the guard did are history, not news (the first look after an update or a restart).
    private readonly long startedAt = DateTime.Now.AddMinutes(-2).ToFileTime();

    /// <summary>A program films the screen. Not a camera: known programs do it all the time, so it is not a signal by itself.</summary>
    public Action<string>? Filmed;

    public CameraWatcher(SignalBus bus) : base(bus) { }
    public override string Name => "camera";

    protected override Dictionary<string, string> Look()
    {
        if (File.Exists(Db))
        {
            try
            {
                LookInDatabase();
                return new Dictionary<string, string>(seen);
            }
            catch (UnauthorizedAccessException) { } // not SYSTEM (self-check as administrator): the registry still helps
        }
        return LookInRegistry();
    }

    /// <summary>
    /// Keeps, per program and device, when its last use started. Only rows added since the last look are read
    /// (by their ID), and only when the database or its log has changed: a few rows a minute at most.
    /// </summary>
    private void LookInDatabase()
    {
        var stamp = new[] { Db, Db + "-wal" }.Where(File.Exists).Max(File.GetLastWriteTimeUtc);
        if (stamp == dbStamp)
            return;
        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Db};Mode=ReadOnly;Pooling=False");
        c.Open();
        foreach (var (table, app) in new[]
        {
            ("NonPackagedUsageHistory", "(SELECT StringValue FROM BinaryFullPaths WHERE ID = h.BinaryFullPath)"),
            ("PackagedUsageHistory", "(SELECT StringValue FROM PackageFamilyNames WHERE ID = h.PackageFamilyName)"),
        })
        {
            using var cmd = c.CreateCommand();
            // The first time: the last few thousand rows are enough to know what is in use and what was used lately.
            cmd.CommandText = lastId.TryGetValue(table, out var after)
                ? $"SELECT h.ID, cap.StringValue, {app}, h.LastUsedTimeStart, h.LastUsedTimeStop FROM {table} h JOIN Capabilities cap ON cap.ID = h.Capability WHERE h.ID > $after AND cap.StringValue IN ('webcam', 'microphone', 'graphicsCaptureProgrammatic', 'graphicsCaptureWithoutBorder') ORDER BY h.ID"
                : $"SELECT h.ID, cap.StringValue, {app}, h.LastUsedTimeStart, h.LastUsedTimeStop FROM {table} h JOIN Capabilities cap ON cap.ID = h.Capability WHERE h.ID > (SELECT MAX(ID) FROM {table}) - 5000 AND cap.StringValue IN ('webcam', 'microphone', 'graphicsCaptureProgrammatic', 'graphicsCaptureWithoutBorder') ORDER BY h.ID";
            cmd.Parameters.AddWithValue("$after", after);
            var max = after;
            using (var r = cmd.ExecuteReader())
                while (r.Read())
                {
                    max = Math.Max(max, r.GetInt64(0));
                    if (r.IsDBNull(2))
                        continue;
                    var label = r.GetString(1) switch { "webcam" => "камерата", "microphone" => "микрофона", _ => Peeks.Screen };
                    var key = $"{label}|{r.GetString(2)}";
                    var started = r.GetInt64(3).ToString();
                    if (!seen.TryGetValue(key, out var old) || string.CompareOrdinal(started.PadLeft(20, '0'), old.PadLeft(20, '0')) > 0)
                        seen[key] = started;
                }
            if (max == 0)
            {
                using var top = c.CreateCommand();
                top.CommandText = $"SELECT IFNULL(MAX(ID), 0) FROM {table}";
                max = (long)top.ExecuteScalar()!;
            }
            lastId[table] = max;
        }
        dbStamp = stamp;
    }

    private Dictionary<string, string> LookInRegistry()
    {
        var look = new Dictionary<string, string>();
        foreach (var person in People.Profiles)
            foreach (var (cap, label) in new[] { ("webcam", "камерата"), ("microphone", "микрофона"), ("graphicsCaptureProgrammatic", Peeks.Screen), ("graphicsCaptureWithoutBorder", Peeks.Screen) })
            {
                using var root = person.Hive?.OpenSubKey($@"{Store}\{cap}");
                if (root == null)
                    continue;
                foreach (var app in root.GetSubKeyNames())
                {
                    if (app == "NonPackaged")
                    {
                        using var np = root.OpenSubKey(app);
                        foreach (var exe in np?.GetSubKeyNames() ?? Array.Empty<string>())
                            Use(np!, exe, exe.Replace('#', '\\'), label, look);
                    }
                    else
                        Use(root, app, app, label, look);
                }
            }
        return look;
    }

    private static void Use(RegistryKey parent, string sub, string app, string label, Dictionary<string, string> look)
    {
        using var k = parent.OpenSubKey(sub);
        if (k?.GetValue("LastUsedTimeStart") is long start && start != 0 && k.GetValue("LastUsedTimeStop") is long stop && stop == 0)
            look[$"{label}|{app}"] = "on";
    }

    /// <summary>The same program used the device again (a newer start in the database).</summary>
    protected override void Changed(string key, string before, string after)
    {
        // "on" before is the registry from an older Windows: switching to the database is not a new use.
        if (long.TryParse(after, out var a) && long.TryParse(before, out var b) && a > b)
            Added(key, after);
    }

    protected override void Added(string key, string value)
    {
        if (long.TryParse(value, out var started) && started < startedAt)
            return;
        var label = key[..key.IndexOf('|')];
        var app = key[(key.IndexOf('|') + 1)..];
        if (label == Peeks.Screen)
        {
            Filmed?.Invoke(app);
            return;
        }
        Bus.Raise(new Signal
        {
            // Not learned silently: being filmed or recorded is worth knowing the first time, even while learning.
            Kind = "camera", Severity = Severity.Yellow, Learnable = false,
            Title = T($"{AppName(app)} използва {label}"),
            What = T($"{People.Short(app)} включи {label}."),
            Why = T("Програма с достъп до камерата или микрофона може да те записва."),
            Todo = T("Нормално е по време на разговор. Ако не говориш с никого, спри програмата."),
            Key = "camera|" + key,
        });
    }

    /// <summary>"brave.exe" for a program, "WindowsCamera" for a Store app (Microsoft.WindowsCamera_8wekyb3d8bbwe).</summary>
    private static string AppName(string app)
    {
        if (app.Contains('\\'))
            return Path.GetFileName(app);
        var name = app.Split('_')[0];
        return name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : name;
    }
}
