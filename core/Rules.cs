using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>What kind of program, file or command something is. Lists only; the decisions are in the monitors.</summary>
internal static class Rules
{
    private static HashSet<string> Set(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

    /// <summary>Hosts that run scripts or commands.</summary>
    public static readonly HashSet<string> Interpreters = Set(
        "python.exe", "pythonw.exe", "py.exe", "node.exe", "deno.exe", "bun.exe",
        "powershell.exe", "pwsh.exe", "cmd.exe", "bash.exe", "sh.exe", "wsl.exe",
        "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe",
        "certutil.exe", "bitsadmin.exe", "msiexec.exe");

    /// <summary>Programs that read personal files for a living (search, antivirus, sync). Their reads are not a sweep.</summary>
    public static readonly HashSet<string> Readers = Set(
        "System", "explorer.exe", "SearchProtocolHost.exe", "SearchIndexer.exe", "SearchFilterHost.exe",
        "MsMpEng.exe", "MpDefenderCoreService.exe", "NisSrv.exe", "OneDrive.exe", "Dropbox.exe", "GoogleDriveFS.exe",
        "Messiah.Core.exe", "dllhost.exe", "SearchHost.exe", "StartMenuExperienceHost.exe", "backgroundTaskHost.exe");

    /// <summary>Processes that sit at the top of everyone's tree. A story stops before them.</summary>
    public static readonly HashSet<string> Roots = Set(
        "System", "Idle", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "svchost.exe",
        "userinit.exe", "explorer.exe", "WindowsTerminal.exe", "OpenConsole.exe", "conhost.exe", "sihost.exe");

    /// <summary>Never stopped by Messiah.</summary>
    public static readonly HashSet<string> Untouchable = Set(
        "System", "Idle", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe",
        "svchost.exe", "explorer.exe", "dwm.exe", "fontdrvhost.exe", "MsMpEng.exe", "Messiah.Core.exe", "Messiah.exe");

    public static readonly HashSet<string> Browsers = Set(
        "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe", "iexplore.exe");

    /// <summary>Where a malicious attachment or page usually starts: mail, Office, PDF readers, browsers.</summary>
    public static readonly HashSet<string> DocumentOpeners = Set(
        "outlook.exe", "olk.exe", "thunderbird.exe", "winword.exe", "excel.exe", "powerpnt.exe", "onenote.exe",
        "acrord32.exe", "acrobat.exe", "foxitpdfreader.exe", "foxitreader.exe", "sumatrapdf.exe",
        "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe");

    /// <summary>AI tools and agents. Matched against the program name, its folders and its command line.</summary>
    private static readonly Regex AiTool = new(
        @"claude|anthropic|cursor|windsurf|copilot|codex|openai|chatgpt|gemini|ollama|lm[\s-]?studio|lmstudio|" +
        @"aider|cline|continue\.dev|tabnine|codeium|kobold|pinokio|comfyui|anythingllm|open[\s-]?webui|" +
        @"gpt4all|jan\.ai|text-generation|sillytavern|open-interpreter|crewai|autogen|langchain|llama",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// An AI tool: by its program name or folder, or a script host whose command runs an agent
    /// (for example node running @anthropic-ai/claude-code).
    /// </summary>
    public static bool IsAiTool(string image, string commandLine)
    {
        var name = Path.GetFileName(image);
        if (AiTool.IsMatch(name) || AiTool.IsMatch(Path.GetDirectoryName(image) ?? ""))
            return true;
        return Interpreters.Contains(name) && AiTool.IsMatch(commandLine);
    }

    /// <summary>A program living where anyone can drop files: not Windows, not Program Files.</summary>
    public static bool IsUserWritable(string image)
    {
        if (image.Length == 0)
            return false;
        var lower = image.ToLowerInvariant();
        return lower.Contains(@"\appdata\") || lower.Contains(@"\downloads\") || lower.Contains(@"\temp\") ||
               lower.Contains(@"\users\public\") || lower.Contains(@"\programdata\") ||
               (lower.Contains(@"\users\") && !lower.Contains(@"\program files"));
    }

    /// <summary>The full path of the program from its command line, when it starts with one and names the same file.</summary>
    public static string ImageFromCommandLine(string commandLine, string fileName)
    {
        var cmd = commandLine.TrimStart();
        string first;
        if (cmd.StartsWith('"'))
        {
            var end = cmd.IndexOf('"', 1);
            first = end > 0 ? cmd[1..end] : "";
        }
        else
        {
            var end = cmd.IndexOf(' ');
            first = end > 0 ? cmd[..end] : cmd;
        }
        if (first.Length < 4 || first[1] != ':' || !first.Contains('\\'))
            return "";
        if (!first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            first += ".exe";
        return Path.GetFileName(first).Equals(fileName, StringComparison.OrdinalIgnoreCase) ? first : "";
    }

    public static bool IsTempOrDownloads(string image)
    {
        var lower = image.ToLowerInvariant();
        return lower.Contains(@"\appdata\local\temp\") || lower.Contains(@"\downloads\") || lower.Contains(@"\windows\temp\");
    }

    // --- Commands that fetch and run code -------------------------------------------------------

    private static readonly (Regex Rx, Severity Sev, string Text)[] Commands =
    {
        (new(@"(iex|invoke-expression).{0,80}(downloadstring|invoke-webrequest|iwr\b|irm\b|invoke-restmethod|net\.webclient)|" +
             @"(downloadstring|invoke-webrequest|iwr\b|irm\b|invoke-restmethod|net\.webclient).{0,200}(iex|invoke-expression)", RegexOptions.IgnoreCase), Severity.Red,
            T("сваля код от интернет и веднага го изпълнява")),
        (new(@"(curl|wget)[^|]{0,300}\|\s*(python|py|sh|bash|powershell|pwsh|iex|node)\b", RegexOptions.IgnoreCase), Severity.Red,
            T("сваля скрипт и го подава направо на интерпретатор")),
        (new(@"certutil(\.exe)?\s.*-urlcache", RegexOptions.IgnoreCase), Severity.Red,
            T("certutil сваля файл (вграден инструмент на Windows, често ползван за атаки)")),
        (new(@"bitsadmin(\.exe)?\s.*/transfer", RegexOptions.IgnoreCase), Severity.Yellow,
            T("bitsadmin сваля файл")),
        (new(@"mshta(\.exe)?\s+[""']?(https?:|javascript:|vbscript:)", RegexOptions.IgnoreCase), Severity.Red,
            T("mshta изпълнява скрипт от адрес")),
        (new(@"rundll32(\.exe)?\s.*(javascript:|https?:)", RegexOptions.IgnoreCase), Severity.Red,
            T("rundll32 изпълнява скрипт или адрес")),
        (new(@"regsvr32(\.exe)?\s.*/i:\s*https?:", RegexOptions.IgnoreCase), Severity.Red,
            T("regsvr32 зарежда скрипт от адрес")),
        (new(@"(set-mppreference|add-mppreference).{0,80}(exclusion|disablerealtime|disableioav|disablebehavior)", RegexOptions.IgnoreCase), Severity.Red,
            T("команда, която отслабва Windows Defender")),
        (new(@"vssadmin(\.exe)?\s+delete\s+shadows|wbadmin(\.exe)?\s+delete|bcdedit(\.exe)?.*recoveryenabled\s+no", RegexOptions.IgnoreCase), Severity.Red,
            T("изтрива резервните копия на Windows (типично за криптиращ вирус)")),
    };

    private static readonly Regex Encoded =
        new(@"\s[-/\u2013\u2014\u2015](?:e|ec|en|enc|enco|encod|encode|encoded|encodedc|encodedco|encodedcom|encodedcomm|encodedcomma|encodedcomman|encodedcommand)[\s:]+[""']?([A-Za-z0-9+/=]{16,})", RegexOptions.IgnoreCase);
    private static readonly Regex PowerShellName = new(@"\b(powershell|pwsh)(\.exe|\b)", RegexOptions.IgnoreCase);

    /// <summary>The text hidden in "powershell -EncodedCommand ...", or null when there is none.</summary>
    public static string? HiddenCommand(string commandLine)
    {
        var m = Encoded.Match(commandLine);
        if (!m.Success)
            return null;
        string? text = null;
        // Windows cuts long command lines in its events. Then what did arrive is read, not nothing.
        var code = m.Groups[1].Value.TrimEnd('=');
        var whole = code.Length % 4 != 1 && m.Index + m.Length < commandLine.Length || m.Groups[1].Value.Length % 4 == 0;
        code = code[..(code.Length - (code.Length % 4 == 1 ? 1 : 0))];
        try
        {
            var bytes = Convert.FromBase64String(code.PadRight((code.Length + 3) / 4 * 4, '='));
            text = System.Text.Encoding.Unicode.GetString(bytes, 0, bytes.Length / 2 * 2) + (whole ? "" : " …");
        }
        catch (FormatException) { }
        if (PowerShellName.IsMatch(commandLine))
            return text ?? T("(не може да бъде разчетена)");
        // Under another name it counts only when it really is hidden text: "grep -e LongWord" is not.
        return text != null && text.Count(c => c is >= ' ' and <= '~' or '\r' or '\n' or '\t') >= text.Length * 0.8 ? text : null;
    }

    /// <summary>The same command under another path of the program: bash starts itself again to run what it was given.</summary>
    public static bool SameCommand(string a, string b)
    {
        a = AfterProgram(a);
        b = AfterProgram(b);
        if (a.Length > b.Length)
            (a, b) = (b, a);
        // Cut lines end at different places.
        return a.Length > 0 && (a.Length == b.Length || a.Length >= 200) && b.StartsWith(a, StringComparison.Ordinal);
    }

    private static string AfterProgram(string line)
    {
        line = line.Trim();
        var end = line.StartsWith('"') ? line.IndexOf('"', 1) + 1 : line.IndexOf(' ');
        return end <= 0 ? "" : line[end..].Trim();
    }

    // git commit -m "...", gh release create --notes "...": the text is a message to people, not a command.
    private static readonly HashSet<string> MessageVerbs = new(StringComparer.OrdinalIgnoreCase) { "commit", "tag", "notes", "release", "pr", "issue" };

    internal static bool IsMessageOnly(string commandLine)
    {
        var line = commandLine.TrimStart();
        string first, rest;
        if (line.StartsWith('"'))
        {
            var close = line.IndexOf('"', 1);
            if (close < 0)
                return false;
            first = line[1..close];
            rest = line[(close + 1)..];
        }
        else
        {
            var space = line.IndexOf(' ');
            first = space < 0 ? line : line[..space];
            rest = space < 0 ? "" : line[space..];
        }
        var name = Path.GetFileNameWithoutExtension(first.Replace('/', '\\').Split('\\')[^1]);
        if (!name.Equals("git", StringComparison.OrdinalIgnoreCase) && !name.Equals("gh", StringComparison.OrdinalIgnoreCase))
            return false;
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i] == "-c" || words[i] == "-C") { i++; continue; } // git -c name=value, git -C folder
            if (words[i].StartsWith('-'))
                continue;
            return MessageVerbs.Contains(words[i]);
        }
        return false;
    }

    public static (Severity Sev, string Text)? DangerousCommand(string commandLine)
    {
        if (commandLine.Length < 8 || IsMessageOnly(commandLine))
            return null;
        foreach (var (rx, sev, text) in Commands)
            if (rx.IsMatch(commandLine))
                return (sev, text);
        return null;
    }

    // --- Secrets ----------------------------------------------------------------------------------

    private static readonly (string Root, string Owner)[] BrowserRoots =
    {
        (@"\Google\Chrome\User Data\", "chrome.exe"),
        (@"\Microsoft\Edge\User Data\", "msedge.exe"),
        (@"\BraveSoftware\Brave-Browser\User Data\", "brave.exe"),
        (@"\Vivaldi\User Data\", "vivaldi.exe"),
        (@"\Opera Software\", "opera.exe"),
        (@"\Mozilla\Firefox\Profiles\", "firefox.exe"),
    };

    private static readonly string[] BrowserSecretFiles =
        { "Login Data", "Cookies", "Web Data", "Local State", "logins.json", "key4.db", "cookies.sqlite" };

    private static readonly (string Mark, string What, string[] Owners)[] OtherSecrets =
    {
        ("recovery-codes", T("кодове за възстановяване на акаунт"), Array.Empty<string>()),
        ("recovery_codes", T("кодове за възстановяване на акаунт"), Array.Empty<string>()),
        ("backup-codes", T("резервни кодове за вход"), Array.Empty<string>()),
        ("backup_codes", T("резервни кодове за вход"), Array.Empty<string>()),
        (@"\.ssh\", T("SSH ключове"), new[] { "ssh.exe", "ssh-agent.exe", "git.exe", "sshd.exe", "ssh-keygen.exe" }),
        (@"\Microsoft\Credentials\", T("запазени пароли на Windows"), new[] { "lsass.exe", "svchost.exe" }),
        (@"\Microsoft\Protect\", T("ключовете за шифроване на Windows"), new[] { "lsass.exe", "svchost.exe" }),
        (@"\wallet.dat", T("крипто портфейл"), Array.Empty<string>()),
        (@"\Exodus\", T("крипто портфейл Exodus"), new[] { "Exodus.exe" }),
        (@"\Electrum\wallets\", T("крипто портфейл Electrum"), new[] { "electrum.exe" }),
        (@"\Ethereum\keystore\", T("крипто ключове Ethereum"), Array.Empty<string>()),
        (@"\MetaMask\", T("крипто портфейл MetaMask"), Array.Empty<string>()),
        (@"\.aws\credentials", T("ключове за AWS"), new[] { "aws.exe" }),
        (@"\.azure\", T("ключове за Azure"), new[] { "az.exe" }),
        (@"\.docker\config.json", T("ключове за Docker"), new[] { "docker.exe", "com.docker.backend.exe" }),
        (@"\.git-credentials", T("пароли за Git"), new[] { "git.exe", "git-credential-manager.exe" }),
        (@"\.npmrc", T("ключ за npm"), new[] { "node.exe", "npm.exe" }),
        (@"\.pypirc", T("ключ за PyPI"), Array.Empty<string>()),
        (@"\Telegram Desktop\tdata\", T("сесията на Telegram"), new[] { "Telegram.exe" }),
        (@"\discord\Local Storage\", T("сесията на Discord"), new[] { "Discord.exe" }),
    };

    /// <summary>A blank to copy from (.env.example), which a project keeps in git on purpose: no keys in it.</summary>
    private static readonly Regex EnvTemplate = new(@"\.(example|sample|template|dist|defaults?|tmpl|tpl)$", RegexOptions.IgnoreCase);

    /// <summary>What secret this path is, if any, for this reader. A program reading its own data is not a secret access.</summary>
    public static string? Secret(string path, string reader)
    {
        var file = Path.GetFileName(path);
        if ((file.Equals(".env", StringComparison.OrdinalIgnoreCase) || file.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)) &&
            !EnvTemplate.IsMatch(file))
            return T("файл с ключове (.env)");
        foreach (var (root, owner) in BrowserRoots)
        {
            if (!path.Contains(root, StringComparison.OrdinalIgnoreCase))
                continue;
            if (reader.Equals(owner, StringComparison.OrdinalIgnoreCase))
                return null;
            foreach (var name in BrowserSecretFiles)
                if (file.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                    return T("пароли и бисквитки на браузъра (") + Path.GetFileNameWithoutExtension(owner) + ")";
            return null;
        }
        foreach (var (mark, what, owners) in OtherSecrets)
            if (path.Contains(mark, StringComparison.OrdinalIgnoreCase))
                return owners.Contains(reader, StringComparer.OrdinalIgnoreCase) ? null : what;
        return null;
    }

    /// <summary>Quick check without knowing the reader: could this be a secret for someone?</summary>
    public static bool MaybeSecret(string path) => Secret(path, "") != null;

    private static readonly string[] NotPersonal = { @"\desktop.ini", @"\WindowsPowerShell\", @"\PowerShell\", @"\thumbs.db" };

    // Programs, installers and shortcuts are not your data, wherever they lie: security tools read programs to hash and
    // check them, and every file dialog opens the shortcuts on the desktop to show their icons.
    // Secrets are decided separately and stay red.
    private static readonly HashSet<string> ProgramFiles = Set(".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".dll", ".sys", ".msp", ".lnk", ".url");

    public static bool IsPersonalData(string path) =>
        People.IsPersonal(path) && !NotPersonal.Any(n => path.Contains(n, StringComparison.OrdinalIgnoreCase)) &&
        !ProgramFiles.Contains(Path.GetExtension(path));

    /// <summary>This computer, the home network, or a call to everyone on it (multicast, broadcast).</summary>
    public static bool IsLocalAddress(string addr) =>
        addr.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) ? IsLocalAddress(addr[7..]) :
        addr is "255.255.255.255" or "0.0.0.0" or "::" || addr.StartsWith("ff", StringComparison.OrdinalIgnoreCase) ||
        (addr.IndexOf('.') == 3 && int.TryParse(addr.AsSpan(0, 3), out var first) && first is >= 224 and <= 239) ||
        addr.StartsWith("127.") || addr == "::1" || addr.StartsWith("10.") || addr.StartsWith("192.168.") ||
        addr.StartsWith("169.254.") || addr.StartsWith("fe80", StringComparison.OrdinalIgnoreCase) ||
        addr.StartsWith("fc", StringComparison.OrdinalIgnoreCase) || addr.StartsWith("fd", StringComparison.OrdinalIgnoreCase) ||
        (addr.StartsWith("172.") && addr.Split('.') is { Length: > 1 } parts && int.TryParse(parts[1], out var b) && b is >= 16 and <= 31);

    public static string Kb(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1048576.0:0.0} MB" : $"{bytes / 1024.0:0} KB";
    public static string Cut(string s, int max) => s.Length <= max ? s : Each(s, x => x.Length <= max ? x : x[..max] + "…");

    // --- Programs ------------------------------------------------------------------------------------

    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    /// <summary>Part of Windows itself (protected by Windows, signed through catalogs).</summary>
    public static bool IsWindows(string image) =>
        image.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase) &&
        !image.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> SetupNames = Set(
        "SetupHost.exe", "SetupPrep.exe", "SetupPlatform.exe", "WindowsUpdateBox.exe", "TiWorker.exe",
        "TrustedInstaller.exe", "MoUsoCoreWorker.exe", "wuaucltcore.exe", "wuauclt.exe", "UsoClient.exe");

    /// <summary>The Windows updater and installer, run from Windows or from the folders it unpacks an upgrade into
    /// (only administrators can write there). It looks through every disk for programs that would not survive
    /// the upgrade; stopping it breaks the update.</summary>
    public static bool IsWindowsSetup(string image)
    {
        if (!SetupNames.Contains(Path.GetFileName(image)))
            return false;
        var drive = Path.GetPathRoot(WindowsDir) ?? @"C:\";
        return IsWindows(image) ||
               new[] { "$WINDOWS.~BT", "$WINDOWS.~WS", "$WinREAgent" }.Any(d =>
                   image.StartsWith(Path.Combine(drive, d) + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private static readonly Regex VersionPart = new(@"\\(v?\d+(\.\d+)+[^\\]*|[0-9a-f]{12,}|app-\d[^\\]*)(?=\\)", RegexOptions.IgnoreCase);
    private static readonly Regex StorePackage = new(@"\\WindowsApps\\([^_\\]+)_[^\\]+", RegexOptions.IgnoreCase);

    /// <summary>The program's path without version folders, so an update is still the same program.</summary>
    public static string Stable(string image) =>
        VersionPart.Replace(StorePackage.Replace(image.ToLowerInvariant(), @"\windowsapps\$1_*"), @"\*");

    private static readonly Regex RemoteTool = new(
        @"^(anydesk|teamviewer\w*|tv_w32|tv_x64|rustdesk|screenconnect\.\w+|connectwisecontrol\.\w+|strwinclt|splashtop\w*|srserver|" +
        @"ammyy\w*|aa_v3|winvnc|tvnserver|vncserver|uvnc_\w+|remotepcservice|remotepc\w*|meshagent|ateraagent|supremo\w*|" +
        @"logmein\w*|lmiguardian|quickassist|remoting_host|chromeremotedesktophost|dwagent|dwrcs|getscreen\w*|hoptodesk|parsecd)\.exe$",
        RegexOptions.IgnoreCase);

    /// <summary>A program for controlling this computer from elsewhere.</summary>
    public static bool IsRemoteTool(string name) => RemoteTool.IsMatch(name);
}
