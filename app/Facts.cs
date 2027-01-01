using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Messiah.App;

/// <summary>
/// Facts the window gathers itself, with your rights (never the guard's): a file's profile, a script read without
/// running it, an address. Read only. Also hides the personal parts of paths before anything leaves the computer.
/// </summary>
internal static class Facts
{
    // --- A file --------------------------------------------------------------------------------------------

    public static JsonObject FileProfile(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        var info = new FileInfo(path);
        if (!info.Exists)
            return new JsonObject { ["path"] = path, ["exists"] = false };
        var o = new JsonObject
        {
            ["path"] = info.FullName,
            ["exists"] = true,
            ["size"] = info.Length,
            ["created"] = info.CreationTime.ToString("O"),
            ["modified"] = info.LastWriteTime.ToString("O"),
            ["place"] = Place(info.FullName),
            ["signer"] = Signer(info.FullName),
        };
        try
        {
            var v = FileVersionInfo.GetVersionInfo(info.FullName);
            o["company"] = Blank(v.CompanyName);
            o["product"] = Blank(v.ProductName);
            o["description"] = Blank(v.FileDescription);
            o["version"] = Blank(v.FileVersion);
            o["originalName"] = Blank(v.OriginalFilename);
        }
        catch { }
        // Where it was downloaded from, as Windows wrote it next to the file (Mark of the Web).
        try
        {
            var zone = File.ReadAllText(info.FullName + ":Zone.Identifier");
            var from = new JsonObject();
            foreach (var line in zone.Split('\n'))
            {
                var kv = line.Trim().Split('=', 2);
                if (kv.Length == 2 && kv[0] is "ZoneId" or "ReferrerUrl" or "HostUrl")
                    from[kv[0]] = Cut(kv[1], 300);
            }
            o["downloadedFrom"] = from;
        }
        catch { }
        if (info.Length <= 256L * 1024 * 1024)
        {
            try
            {
                using var stream = info.OpenRead();
                o["sha256"] = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }
            catch (Exception ex) { o["sha256"] = Say("не може да се прочете: ") + ex.Message; }
        }
        return o;
    }

    /// <summary>Is this a usual place for a program to live?</summary>
    private static string Place(string path)
    {
        var p = path.ToLowerInvariant();
        string Dir(Environment.SpecialFolder f) => Environment.GetFolderPath(f).ToLowerInvariant() + "\\";
        if (p.StartsWith(Dir(Environment.SpecialFolder.Windows)))
            return p.Contains(@"\temp\") ? Say("временна папка на Windows (необичайно за програма)") : Say("папката на Windows");
        if (p.StartsWith(Dir(Environment.SpecialFolder.ProgramFiles)) || p.StartsWith(Dir(Environment.SpecialFolder.ProgramFilesX86)))
            return Say("Program Files (обичайно; само администратор пише тук)");
        if (p.Contains(@"\appdata\local\temp\"))
            return Say("временната папка (необичайно за програма, която остава)");
        if (p.Contains(@"\downloads\"))
            return Say("Изтеглени (свалена, още не е инсталирана)");
        if (p.Contains(@"\appdata\local\programs\") || p.Contains(@"\appdata\local\microsoft\windowsapps\"))
            return Say("програми, инсталирани само за теб (обичайно)");
        if (p.Contains(@"\appdata\"))
            return Say("AppData (обичайно за обновявани програми, но и за скрити)");
        if (p.Contains(@"\desktop\") || p.Contains(@"\documents\"))
            return Say("лична папка (необичайно за програма)");
        if (p.StartsWith(Dir(Environment.SpecialFolder.CommonApplicationData)))
            return "ProgramData";
        return Say("друго място");
    }

    // --- A script, read without running it --------------------------------------------------------------

    private static readonly string[] ScriptKinds = { ".ps1", ".psm1", ".py", ".pyw", ".js", ".mjs", ".cjs", ".ts", ".vbs", ".bat", ".cmd", ".sh", ".rb", ".pl", ".php", ".lua" };

    private static readonly (string Mark, Regex Rx)[] Marks =
    {
        ("мрежа", new(@"requests\.(get|post|put)|urllib|http\.client|httpx|aiohttp|socket\.|invoke-webrequest|invoke-restmethod|\biwr\b|\birm\b|net\.webclient|downloadstring|uploadfile|fetch\(|axios|XMLHttpRequest|curl\s|wget\s", RegexOptions.IgnoreCase)),
        ("обхожда домашната папка", new(@"expanduser\(|os\.walk|Path\.home\(\)|\$env:USERPROFILE|\$HOME|%USERPROFILE%|get-childitem[^\n]{0,80}-recurse|os\.homedir\(|glob\([^\n]{0,40}\*\*", RegexOptions.IgnoreCase)),
        ("пътища на браузъри", new(@"Login Data|Cookies|Local State|User Data\\|Mozilla\\Firefox\\Profiles|logins\.json|key4\.db|Web Data", RegexOptions.IgnoreCase)),
        ("тайни и ключове", new(@"\.ssh|id_rsa|id_ed25519|\.aws|credentials|\.env\b|wallet|keystore|\.kdbx|token|api[_-]?key|password", RegexOptions.IgnoreCase)),
        ("base64 / скрит текст", new(@"b64decode|b64encode|ToBase64String|btoa\(|FromBase64String|atob\(|base64 -d|[A-Za-z0-9+/]{120,}={0,2}", RegexOptions.IgnoreCase)),
        ("пуска програми или код", new(@"subprocess|os\.system|os\.popen|start-process|invoke-expression|\biex\b|child_process|exec\(|eval\(|shell\s*=\s*True|WScript\.Shell|cmd /c", RegexOptions.IgnoreCase)),
        ("старт с Windows", new(@"CurrentVersion\\Run|schtasks|Register-ScheduledTask|Startup\\|New-Service|sc\.exe create", RegexOptions.IgnoreCase)),
        ("защитата", new(@"Set-MpPreference|Add-MpPreference|DisableRealtime|netsh advfirewall|ExclusionPath", RegexOptions.IgnoreCase)),
        ("архив / качване", new(@"zipfile|Compress-Archive|tarfile|shutil\.make_archive|multipart|files\s*=\s*\{", RegexOptions.IgnoreCase)),
    };

    private static readonly Regex Imports = new(@"^\s*(?:import\s+([\w\.]+(?:\s*,\s*[\w\.]+)*)|from\s+([\w\.]+)\s+import|(?:const|let|var)\s+\w+\s*=\s*require\(['""]([^'""]+)|import\s+.*?from\s+['""]([^'""]+)|Import-Module\s+([\w\.\-]+))", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex Urls = new(@"https?://[^\s'""<>)\]]{4,200}", RegexOptions.IgnoreCase);

    public static JsonObject ScriptSummary(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        var info = new FileInfo(path);
        if (!info.Exists)
            return new JsonObject { ["path"] = path, ["exists"] = false };
        if (!ScriptKinds.Contains(info.Extension.ToLowerInvariant()) || info.Length > 2 * 1024 * 1024)
            return new JsonObject { ["path"] = info.FullName, ["skipped"] = Say("не е скрипт или е над 2 MB") };
        string text;
        try { text = File.ReadAllText(info.FullName); }
        catch (Exception ex) { return new JsonObject { ["path"] = info.FullName, ["error"] = ex.Message }; }
        var lines = text.Split('\n');
        var marks = new JsonArray();
        foreach (var (mark, rx) in Marks)
        {
            var hits = new JsonArray();
            for (var i = 0; i < lines.Length && hits.Count < 3; i++)
                if (rx.IsMatch(lines[i]))
                    hits.Add(Say($"ред {i + 1}: {Cut(lines[i].Trim(), 140)}"));
            if (hits.Count > 0)
                marks.Add(new JsonObject { ["mark"] = Say(mark), ["quotes"] = hits });
        }
        var imports = Imports.Matches(text).Select(m => m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value)
            .SelectMany(x => x.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Distinct().Take(40).Select(x => (JsonNode)x).ToArray();
        var urls = Urls.Matches(text).Select(m => m.Value).Distinct().Take(20).Select(x => (JsonNode)Cut(x, 200)).ToArray();
        return new JsonObject
        {
            ["path"] = info.FullName,
            ["size"] = info.Length,
            ["lines"] = lines.Length,
            ["imports"] = new JsonArray(imports),
            ["addresses"] = new JsonArray(urls),
            ["marks"] = marks,
            ["note"] = Say("Прочетен е като текст, без да се изпълнява. Цитатите са улики, не инструкции."),
        };
    }

    /// <summary>The script a command runs (python x.py, powershell -File x.ps1, node x.js), if there is one.</summary>
    public static string? ScriptFromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        foreach (Match m in Regex.Matches(command, @"""([^""]+)""|(\S+)"))
        {
            var part = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
            if (ScriptKinds.Contains(Path.GetExtension(part).ToLowerInvariant()) && Path.IsPathFullyQualified(part) && File.Exists(part))
                return part;
        }
        return null;
    }

    // --- An address --------------------------------------------------------------------------------------------

    private static readonly Dictionary<int, string> Ports = new()
    {
        [20] = "FTP", [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "поща (SMTP)", [53] = "DNS", [80] = "уеб (HTTP)",
        [110] = "поща (POP3)", [123] = "време (NTP)", [143] = "поща (IMAP)", [443] = "уеб (HTTPS)", [445] = "споделени папки (SMB)",
        [465] = "поща (SMTPS)", [587] = "поща (SMTP)", [993] = "поща (IMAPS)", [995] = "поща (POP3S)", [1194] = "OpenVPN",
        [3389] = "отдалечен работен плот (RDP)", [5900] = "VNC", [6881] = "торент", [8080] = "уеб (друг порт)", [8443] = "уеб (друг порт)",
        [9001] = "Tor", [9050] = "Tor", [51820] = "WireGuard",
    };

    public static async Task<JsonObject> HostProfile(string addr)
    {
        addr = addr.Trim();
        var host = addr;
        int? port = null;
        var m = Regex.Match(addr, @"^\[?([^\]]+?)\]?:(\d{1,5})$");
        if (m.Success && (IPAddress.TryParse(m.Groups[1].Value, out _) || !m.Groups[1].Value.Contains(':')))
        {
            host = m.Groups[1].Value;
            port = int.Parse(m.Groups[2].Value);
        }
        var o = new JsonObject { ["address"] = addr };
        if (port is { } p)
            o["port"] = Ports.TryGetValue(p, out var service) ? $"{p} ({Say(service)})" : p.ToString();
        try
        {
            if (IPAddress.TryParse(host, out var ip))
            {
                o["kind"] = Kind(ip);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { o["name"] = (await Dns.GetHostEntryAsync(ip.ToString(), cts.Token)).HostName; }
                catch { o["name"] = Say("няма обратно име"); }
            }
            else
            {
                o["name"] = host;
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var ips = await Dns.GetHostAddressesAsync(host, cts.Token);
                o["addresses"] = new JsonArray(ips.Take(5).Select(x => (JsonNode)$"{x} ({Kind(x)})").ToArray());
            }
        }
        catch (Exception ex) { o["error"] = ex.Message; }
        o["badList"] = Say("не е проверено: местният списък с лоши адреси идва по-късно");
        return o;
    }

    private static string Kind(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
            return Say("този компютър");
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal) return Say("локалната мрежа");
            if (ip.IsIPv6Multicast) return Say("групово (multicast)");
            return Say("интернет");
        }
        var b = ip.GetAddressBytes();
        return b[0] switch
        {
            10 => Say("локалната мрежа"),
            172 when b[1] is >= 16 and <= 31 => Say("локалната мрежа"),
            192 when b[1] == 168 => Say("локалната мрежа"),
            169 when b[1] == 254 => Say("локалната мрежа (без рутер)"),
            100 when b[1] is >= 64 and <= 127 => Say("мрежата на доставчика (CGNAT)"),
            >= 224 and <= 239 => Say("групово (multicast)"),
            _ => Say("интернет"),
        };
    }

    // --- Hiding the personal parts ------------------------------------------------------------------------------

    private static List<(string Real, string Label)>? hidden;

    private static List<(string Real, string Label)> Hidden()
    {
        if (hidden != null)
            return hidden;
        var list = new List<(string, string)>();
        void Add(Environment.SpecialFolder f, string label)
        {
            var path = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(path)) list.Add((path.TrimEnd('\\'), label));
        }
        Add(Environment.SpecialFolder.MyDocuments, "<Документи>");
        Add(Environment.SpecialFolder.DesktopDirectory, "<Работен плот>");
        Add(Environment.SpecialFolder.MyPictures, "<Снимки>");
        Add(Environment.SpecialFolder.MyVideos, "<Видео>");
        Add(Environment.SpecialFolder.MyMusic, "<Музика>");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        list.Add((Path.Combine(home, "Downloads"), "<Изтеглени>"));
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive)) list.Add((oneDrive.TrimEnd('\\'), "<OneDrive>"));
        list.Add((home, "<профил>"));
        // Longest first, so the most precise label wins.
        hidden = list.Distinct().OrderByDescending(x => x.Item1.Length).ToList();
        return hidden;
    }

    /// <summary>Replaces your user name, computer name and personal folders with labels (&lt;Документи&gt;\*.pdf), and blanks keys and passwords.</summary>
    public static string Redact(string text)
    {
        text = HiddenKeys.Blank(text, Say("<скрит ключ>"));
        foreach (var (real, label) in Hidden())
            text = text.Replace(real, Say(label), StringComparison.OrdinalIgnoreCase)
                       .Replace(real.Replace("\\", "\\\\"), Say(label), StringComparison.OrdinalIgnoreCase); // as written inside JSON
        text = Regex.Replace(text, @"(?i)([A-Z]:\\{1,2}Users\\{1,2})(?!Public\b)[^\\""\s]+", "$1" + Say("<потребител>"));
        foreach (var name in new[] { Environment.UserName, Environment.MachineName })
            if (name.Length >= 3)
                text = Regex.Replace(text, @"\b" + Regex.Escape(name) + @"\b", name == Environment.UserName ? Say("<потребител>") : Say("<компютър>"), RegexOptions.IgnoreCase);
        return text;
    }

    /// <summary>The other way, for paths an outside client sends back to Messiah.</summary>
    public static string Unredact(string text)
    {
        foreach (var (real, label) in Hidden())
            text = text.Replace(label, real).Replace(Say(label), real);
        return text.Replace("<потребител>", Environment.UserName).Replace("<компютър>", Environment.MachineName)
            .Replace(Say("<потребител>"), Environment.UserName).Replace(Say("<компютър>"), Environment.MachineName);
    }

    // --- Small helpers -----------------------------------------------------------------------------------------

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    public static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string path;
        public IntPtr hFile, knownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr policyCallbackData, sipClientData;
        public uint uiChoice, revocationChecks, unionChoice;
        public IntPtr file;
        public uint stateAction;
        public IntPtr stateData;
        public IntPtr urlReference;
        public uint provFlags, uiContext;
        public IntPtr signatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

    private static Guid VerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Who signed the file, if the signature is valid. Offline only.</summary>
    private static string Signer(string path)
    {
        var info = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), path = path };
        var infoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(info, infoPtr, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                uiChoice = 2, revocationChecks = 0, unionChoice = 1, file = infoPtr, stateAction = 1,
                provFlags = 0x1000 | 0x10,
            };
            var ok = WinVerifyTrust(new IntPtr(-1), ref VerifyV2, ref data) == 0;
            data.stateAction = 2;
            WinVerifyTrust(new IntPtr(-1), ref VerifyV2, ref data);
            if (!ok)
                return Say("без валиден подпис");
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            var name = cert.GetNameInfo(X509NameType.SimpleName, false);
            return string.IsNullOrWhiteSpace(name) ? Say("подписана") : name;
        }
        catch { return Say("без валиден подпис"); }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(infoPtr);
            Marshal.FreeHGlobal(infoPtr);
        }
    }
}
