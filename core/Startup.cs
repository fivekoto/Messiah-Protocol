using System.Text;
using Microsoft.Win32;

namespace Messiah.Core;

/// <summary>
/// Everything that starts with Windows, and the settings a quiet takeover changes (hosts, proxy, DNS, trusted
/// roots, browser extensions, Defender exclusions), for reading in the window. Gathered only when it is asked
/// for: nothing here runs in the background. Turning an entry off (and back on) goes through NoStart, as a measure.
/// </summary>
internal static class Startup
{
    private static readonly string[] RunKeys =
    {
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
        @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run",
    };
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    /// <summary>Who signed a file, read again only when the file changes.</summary>
    private static readonly Dictionary<string, (DateTime Written, string? Signer)> signers = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Item
    {
        public string Group = "", Where = "", Name = "", Command = "", File = "";
        public string? Signer;
        public bool Windows, On = true, Missing;
        public string Key = ""; // the start of the signal key Messiah uses for this entry
        public List<(int Level, string Text)> Flags = new();
    }

    public static object List(Store store, IReadOnlyList<Watcher> watchers)
    {
        var items = new List<Item>();
        Logins(items);
        Tasks(items);
        Services(items);
        Deep(items);
        foreach (var i in items)
            Judge(i);

        var history = store.KeyHistory("autorun|");
        var installed = store.GetState("installedAt");
        var viewed = store.GetState("startupViewedAt");
        var measures = store.Measures(true).Where(m => (string?)m["kind"] == "nostart").ToDictionary(m => (string)m["detail"]!, m => (long)m["id"]!);
        return new
        {
            Installed = installed,
            Viewed = viewed,
            Items = items.Select(i =>
            {
                var h = history.Where(r => ((string)r["key"]!).StartsWith("autorun|" + i.Key + "|", StringComparison.OrdinalIgnoreCase)).ToList();
                var first = h.Select(r => (string)r["first"]!).DefaultIfEmpty().Min();
                var last = h.Select(r => (string)r["last"]!).DefaultIfEmpty().Max();
                var plan = i.Windows ? null : NoStart.Plan(i.Key);
                return new
                {
                    i.Group, i.Where, i.Name, Command = People.Short(i.Command), File = i.File, i.Signer, i.Windows, i.On, i.Missing,
                    Since = first, Changed = last,
                    Signal = h.Select(r => (long)r["id"]!).DefaultIfEmpty().Max(),
                    New = last != null && (viewed == null || string.CompareOrdinal(last, viewed) > 0),
                    Level = i.Flags.Count == 0 ? 0 : i.Flags.Max(f => f.Level),
                    Flags = i.Flags.Select(f => new { f.Level, f.Text }),
                    i.Key,
                    // Can be turned off from the page; Measure: Messiah turned it off and can turn it back on.
                    CanOff = plan != null && i.On,
                    Measure = plan is { } pl && measures.TryGetValue(pl.Label, out var mid) ? mid : (long?)null,
                };
            }).OrderBy(i => i.Windows).ThenByDescending(i => i.Level).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            Settings = Settings(store, watchers, viewed),
        };
    }

    public static bool Seen(Store store)
    {
        store.SetState("startupViewedAt", DateTime.Now.ToString("O"));
        return true;
    }

    // --- Where things start ------------------------------------------------------------------------------

    private static void Logins(List<Item> items)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            foreach (var path in RunKeys)
                RunValues(hklm, path, "HKLM", "компютъра", hklm, items);
        }
        foreach (var person in People.Profiles)
        {
            if (person.Hive == null)
                continue;
            var who = Path.GetFileName(person.Home);
            foreach (var path in RunKeys)
                RunValues(person.Hive, path, person.Sid, who, person.Hive, items);
            Folder(Path.Combine(person.Home, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup"), who, person.Hive, items);
        }
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        Folder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Microsoft\Windows\Start Menu\Programs\Startup"), "всички", machine, items);
    }

    private static void RunValues(RegistryKey root, string path, string hive, string who, RegistryKey approvedRoot, List<Item> items)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            foreach (var name in key?.GetValueNames() ?? Array.Empty<string>())
            {
                if (key!.GetValue(name) is not string command || items.Any(i => i.Key.Equals($"run|{hive}\\{path}|{name}", StringComparison.OrdinalIgnoreCase)))
                    continue;
                var once = path.EndsWith("RunOnce", StringComparison.OrdinalIgnoreCase);
                var policy = path.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase);
                var item = new Item
                {
                    Group = "login", Name = name, Command = command, File = NoStart.ExeOf(command),
                    Where = (once ? T("Веднъж при влизане") : policy ? T("При влизане (чрез правила)") : T("При влизане")) + " · " + T(who),
                    Key = $"run|{hive}\\{path}|{name}",
                    On = once || policy || !IsOff(approvedRoot, root.View == RegistryView.Registry32 && hive == "HKLM" ? "Run32" : "Run", name),
                };
                if (policy)
                    item.Flags.Add((1, T("Записан е в правилата на Windows. Обикновените програми не пишат там.")));
                items.Add(item);
            }
        }
        catch { /* one locked key must not hide the rest */ }
    }

    private static void Folder(string dir, string who, RegistryKey approvedRoot, List<Item> items)
    {
        try
        {
            if (!Directory.Exists(dir))
                return;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (file.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    continue;
                var lnk = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
                var target = lnk ? ShortcutTarget(file) : null;
                var item = new Item
                {
                    Group = "login", Name = Path.GetFileName(file), Where = T($"Папка Startup · {who}"),
                    Command = lnk ? (target is { } t ? (t.Path + " " + t.Args).Trim() : file) : file,
                    File = lnk ? target?.Path ?? "" : file,
                    Key = "startup|" + file,
                    On = !IsOff(approvedRoot, "StartupFolder", Path.GetFileName(file)),
                };
                if (!lnk)
                    item.Flags.Add((2, T("Не е пряк път, а самият файл стои в папката Startup. Обикновено там има само преки пътища.")));
                items.Add(item);
            }
        }
        catch { }
    }

    /// <summary>Windows' own start-up list marks an entry off with a value starting with an odd byte.</summary>
    private static bool IsOff(RegistryKey root, string list, string name)
    {
        try
        {
            using var key = root.OpenSubKey(Approved + list);
            return key?.GetValue(name) is byte[] { Length: > 0 } b && (b[0] & 1) == 1;
        }
        catch { return false; }
    }

    private static void Tasks(List<Item> items)
    {
        var tasks = Path.Combine(Environment.SystemDirectory, "Tasks");
        try
        {
            foreach (var file in Directory.EnumerateFiles(tasks, "*", SearchOption.AllDirectories))
            {
                var name = file[(tasks.Length + 1)..];
                var command = AutorunWatcher.TaskCommand(file);
                if (command.Length == 0)
                    continue; // a task that runs no program (a built-in handler of Windows)
                var exe = NoStart.ExeOf(command.Split("; ")[0]);
                items.Add(new Item
                {
                    Group = "task", Name = name, Where = T("Планирана задача"), Command = command, File = exe,
                    Key = "task|" + name, On = TaskEnabled(file),
                    Windows = name.StartsWith(@"Microsoft\Windows\", StringComparison.OrdinalIgnoreCase) && Rules.IsWindows(Full(exe)),
                });
            }
        }
        catch { }
    }

    private static bool TaskEnabled(string file)
    {
        try
        {
            var xml = System.Xml.Linq.XDocument.Load(file);
            var enabled = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "Enabled" && e.Parent?.Name.LocalName == "Settings");
            return enabled == null || !enabled.Value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }

    private static void Services(List<Item> items)
    {
        using var services = AutorunWatcher.TryOpen(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services");
        foreach (var name in services?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            using var s = AutorunWatcher.TryOpen(services!, name);
            if (s?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string image)
                continue;
            var start = s.GetValue("Start") is int st ? st : 3;
            var exe = Full(NoStart.ExeOf(image));
            var windows = Rules.IsWindows(exe) || image.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase) ||
                          image.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase);
            // Only what starts on its own; a switched-off service is shown when it is not Windows' own (you may have done it).
            if (start > 2 && !(start == 4 && !windows))
                continue;
            var driver = s.GetValue("Type") is int type && (type & 3) != 0;
            items.Add(new Item
            {
                Group = "service", Name = s.GetValue("DisplayName") is string dn && !dn.StartsWith('@') ? $"{dn} ({name})" : name,
                Where = driver ? T("Драйвер") : T("Услуга"), Command = image, File = exe,
                Key = "service|" + name, On = start != 4, Windows = windows,
            });
        }
    }

    private static readonly Dictionary<string, string> WinlogonDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Shell"] = "explorer.exe",
        ["Userinit"] = Path.Combine(Environment.SystemDirectory, "userinit.exe") + ",",
    };

    private static void Deep(List<Item> items)
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using (var winlogon = AutorunWatcher.TryOpen(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon"))
            foreach (var (name, normal) in WinlogonDefaults)
                if (winlogon?.GetValue(name) is string v)
                {
                    var item = new Item
                    {
                        Group = "deep", Name = name, Where = T("Winlogon (влизане в Windows)"), Command = v,
                        File = Full(NoStart.ExeOf(v.Split(',')[0])), Key = "winlogon|" + name,
                        Windows = v.Trim().Equals(normal, StringComparison.OrdinalIgnoreCase),
                    };
                    if (!item.Windows)
                        item.Flags.Add((2, T($"Не е обичайната стойност ({normal}). Програма тук тръгва с всяко влизане в Windows.")));
                    items.Add(item);
                }
        using var ifeo = AutorunWatcher.TryOpen(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options");
        foreach (var exe in ifeo?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            using var k = AutorunWatcher.TryOpen(ifeo!, exe);
            if (k?.GetValue("Debugger") is not string dbg)
                continue;
            var item = new Item
            {
                Group = "deep", Name = exe, Where = T("Подмяна на програма (IFEO)"), Command = dbg,
                File = Full(NoStart.ExeOf(dbg)), Key = "ifeo|" + exe,
            };
            item.Flags.Add((2, T($"Когато нещо пусне {exe}, вместо него тръгва тази команда.")));
            items.Add(item);
        }
        foreach (var (name, command) in WmiStart.Look())
        {
            var item = new Item
            {
                Group = "deep", Name = name, Where = T("Команда при събитие (WMI)"), Command = command,
                File = Full(NoStart.ExeOf(command)), Key = "wmi|" + name,
            };
            item.Flags.Add((2, T("Windows пуска тази команда сам, когато се случи определено събитие. Малко честни програми го ползват.")));
            items.Add(item);
        }
    }

    // --- What looks wrong ------------------------------------------------------------------------------------

    private static void Judge(Item i)
    {
        i.File = Full(i.File);
        var file = i.File.Length > 0 && Path.IsPathFullyQualified(i.File) ? new FileInfo(i.File) : null;
        if (file != null && !file.Exists)
        {
            i.Missing = true;
            i.Flags.Add((1, T("Файлът, който трябва да тръгне, го няма. Остатък от махната програма или нещо изтрито.")));
        }
        var command = Environment.ExpandEnvironmentVariables(i.Command);
        var name = Path.GetFileName(i.File);
        // A program from the Windows folder is Windows' own, unless it is a host for scripts or the command
        // looks bad (malware likes to start powershell.exe or rundll32.exe from there). Winlogon and IFEO are
        // judged on their own above.
        if (!i.Windows && i.Group != "deep" && Rules.IsWindows(i.File) && !Rules.Interpreters.Contains(name) &&
            Rules.HiddenCommand(command) == null && Rules.DangerousCommand(command) == null)
            i.Windows = true;
        if (!i.Windows && file is { Exists: true })
        {
            i.Signer = SignerOf(file);
            // Windows parts that update outside the Windows folder (Defender in ProgramData).
            if (i.Signer is "Microsoft Windows" or "Microsoft Windows Publisher" && !Rules.Interpreters.Contains(name))
                i.Windows = true;
            else if (i.Signer == null && file.FullName.StartsWith(OwnFolder, StringComparison.OrdinalIgnoreCase))
                i.Signer = "Messiah";
        }
        if (i.Windows)
            return;

        var lower = i.File.ToLowerInvariant();
        if (lower.Contains(@"\temp\") || lower.Contains(@"\downloads\") || lower.Contains(@"\users\public\"))
            i.Flags.Add((2, T("Тръгва от временна или обща папка. Там не се инсталират програми.")));
        else if (Rules.IsUserWritable(i.File))
            i.Flags.Add(i.Signer == null
                ? (2, T("Тръгва от папка, в която всяка програма може да пише, и няма подпис."))
                : (0, T("Тръгва от папка на потребителя (така се инсталират някои програми).")));
        if (Rules.HiddenCommand(command) is { } hidden)
            i.Flags.Add((2, T("Пуска скрита (кодирана) команда: ") + Rules.Cut(hidden, 160)));
        else if (Rules.DangerousCommand(command) is { } danger)
            i.Flags.Add(((int)danger.Sev, danger.Text));
        else if (Rules.Interpreters.Contains(Path.GetFileName(i.File)))
            i.Flags.Add((1, T($"Пуска скрипт през {Path.GetFileName(i.File)}, а не обикновена програма.")));
        if (file is { Exists: true } && i.Signer == null && !Rules.Interpreters.Contains(file.Name) &&
            file.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !Rules.IsUserWritable(i.File))
            i.Flags.Add((1, T("Програмата няма подпис: не се знае кой я е направил.")));
        i.Flags.RemoveAll(f => f.Level == 0 && i.Flags.Any(g => g.Level > 0));
    }

    /// <summary>Where Messiah itself is installed (its files are not signed by a company).</summary>
    private static readonly string OwnFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Messiah") + "\\";

    private static string? SignerOf(FileInfo file)
    {
        lock (signers)
        {
            if (signers.TryGetValue(file.FullName, out var known) && known.Written == file.LastWriteTimeUtc)
                return known.Signer;
        }
        var signer = Native.Signer(file.FullName);
        lock (signers)
            signers[file.FullName] = (file.LastWriteTimeUtc, signer);
        return signer;
    }

    /// <summary>A program name with its folder: system32 for a bare name, the expanded path otherwise.</summary>
    private static string Full(string exe)
    {
        exe = Environment.ExpandEnvironmentVariables(exe.Trim().Trim('"'));
        if (exe.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), exe[12..]);
        else if (exe.StartsWith(@"\??\", StringComparison.Ordinal))
            exe = exe[4..];
        else if (exe.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase))
            exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), exe);
        if (exe.Length > 0 && !exe.Contains('\\'))
        {
            var inSystem = Path.Combine(Environment.SystemDirectory, exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : exe + ".exe");
            if (File.Exists(inSystem))
                return inSystem;
        }
        return exe;
    }

    /// <summary>The target and arguments of a .lnk file, read from the file itself (no shell needed under SYSTEM).</summary>
    private static (string Path, string Args)? ShortcutTarget(string lnk)
    {
        try
        {
            var b = File.ReadAllBytes(lnk);
            if (b.Length < 0x4C || BitConverter.ToInt32(b, 0) != 0x4C)
                return null;
            var flags = BitConverter.ToInt32(b, 0x14);
            var at = 0x4C;
            if ((flags & 0x1) != 0)
                at += 2 + BitConverter.ToUInt16(b, at);
            string path = "";
            if ((flags & 0x2) != 0)
            {
                var size = BitConverter.ToInt32(b, at);
                var headerSize = BitConverter.ToInt32(b, at + 4);
                var localOffset = BitConverter.ToInt32(b, at + 16);
                if (headerSize >= 0x24 && BitConverter.ToInt32(b, at + 28) is var uni and > 0)
                    path = Zero(Encoding.Unicode.GetString(b, at + uni, Math.Min(520, b.Length - at - uni)));
                else if (localOffset > 0)
                    path = Zero(Encoding.Default.GetString(b, at + localOffset, Math.Min(260, b.Length - at - localOffset)));
                at += size;
            }
            var unicode = (flags & 0x80) != 0;
            string? Next()
            {
                var count = BitConverter.ToUInt16(b, at);
                var bytes = unicode ? count * 2 : count;
                var s = unicode ? Encoding.Unicode.GetString(b, at + 2, bytes) : Encoding.Default.GetString(b, at + 2, bytes);
                at += 2 + bytes;
                return s;
            }
            var args = "";
            foreach (var (bit, keep) in new[] { (0x4, false), (0x8, path.Length == 0), (0x10, false), (0x20, true) })
            {
                if ((flags & bit) == 0)
                    continue;
                var s = Next() ?? "";
                if (bit == 0x8 && keep)
                    path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(lnk)!, s));
                if (bit == 0x20)
                    args = s;
            }
            return path.Length == 0 ? null : (path, args);
        }
        catch { return null; }
    }

    private static string Zero(string s) => s.IndexOf('\0') is var i and >= 0 ? s[..i] : s;

    // --- Settings a takeover changes ------------------------------------------------------------------------

    private static List<object> Settings(Store store, IReadOnlyList<Watcher> watchers, string? viewed)
    {
        var list = new List<object>();
        Dictionary<string, string> Look(string name)
        {
            try { return watchers.FirstOrDefault(w => w.Name == name)?.Peek() ?? new(); }
            catch { return new(); }
        }
        void Add(string group, string name, string value, string? signalKey, int level, string? flag)
        {
            var h = signalKey == null ? new() : store.KeyHistory(signalKey);
            var first = h.Select(r => (string)r["first"]!).DefaultIfEmpty().Min();
            var last = h.Select(r => (string)r["last"]!).DefaultIfEmpty().Max();
            list.Add(new
            {
                Group = group, Name = name, Value = value, Since = first,
                Signal = h.Select(r => (long)r["id"]!).DefaultIfEmpty().Max(),
                New = last != null && (viewed == null || string.CompareOrdinal(last, viewed) > 0),
                Level = level, Flags = flag == null ? Array.Empty<object>() : new object[] { new { Level = level, Text = flag } },
            });
        }

        foreach (var (line, _) in Look("hosts"))
        {
            var parts = line.Split(' ');
            var local = parts[0] is "127.0.0.1" or "0.0.0.0" or "::1";
            Add("hosts", string.Join(", ", parts.Skip(1)), parts[0], "hosts|" + line,
                local ? 0 : 2, local ? null : T("Води име на сайт към друг адрес. Така се подменят сайтове."));
        }
        foreach (var (key, value) in Look("proxy"))
        {
            if (key == "winhttp")
            {
                // 0x0D-byte value with no server is "direct"; anything longer names a proxy.
                if (value.Length > 40)
                    Add("proxy", T("Прокси на системата (WinHTTP)"), T("зададено"), null, 1, T("Услугите на Windows минават през прокси."));
                continue;
            }
            var p = value.Split('|');
            if (p[0].Length > 0)
                Add("proxy", T("Прокси на браузъра"), p[0], null, 2, T("Трафикът от браузъра минава през този сървър."));
            if (p.Length > 1 && p[1].Length > 0)
                Add("proxy", T("Настройки за прокси от адрес"), p[1], null, 2, T("Браузърът взима настройки за прокси от този адрес."));
        }
        foreach (var (nic, servers) in Look("dns"))
            Add("dns", nic, servers, "dns|" + servers, 0, null);
        foreach (var (key, name) in Look("root-cert"))
        {
            var whose = key[..key.IndexOf('|')];
            Add("root-cert", name, whose == "компютъра" ? T("на компютъра") : T($"на {whose}"), "root-cert|" + key.ToLowerInvariant(), 0, null);
        }
        var extensions = Look("extensions");
        foreach (var (key, name) in extensions.Where(e => !e.Key.StartsWith(ExtensionWatcher.May)))
        {
            var p = key.Split('|');
            var rights = ExtensionRights.Parse(extensions.GetValueOrDefault(ExtensionWatcher.May + key) ?? "");
            var say = ExtensionRights.Say(rights?.Letters ?? "");
            var level = rights is { AllSites: true } || rights?.Letters.Contains('D') == true ? 1 : 0;
            Add("extension", name, $"{p[0]} · {p[1]} · {p[2]}" + (rights == null ? "" : T($" · версия {rights.Version} от {rights.Since:dd.MM.yyyy}")),
                "extension|" + key.ToLowerInvariant(), level, say.Count == 0 ? null : T("Може да: ") + string.Join("; ", say) + ".");
        }
        foreach (var (key, _) in Look("defender"))
        {
            if (!key.StartsWith("exclusion|"))
                continue;
            var p = key.Split('|', 3);
            Add("defender", People.Short(p[2]), p[1], "defender|" + key, 1, T("Defender не проверява това."));
        }
        return list;
    }
}
