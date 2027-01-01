using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// Files that tell AI coding agents what to do: CLAUDE.md, AGENTS.md, .cursorrules, their settings and MCP lists.
/// An agent reads them at the start of every session and does what they say, so a poisoned one is a way in
/// (the "AI-Hulud" worm of December 2026 spread by adding a command to them in shared repositories).
///
/// Whenever such a file is written or opened, Messiah reads it once it has settled and looks for:
///   - a command that downloads and runs code, encoded PowerShell, base64 that is decoded and run,
///     or secrets being sent somewhere (red);
///   - text hidden from people (invisible Unicode) or a long encoded blob (yellow);
///   - a new command the agent will run by itself: a hook, a status line, a key helper or an MCP server
///     (yellow, red if the command itself looks dangerous).
/// Each finding is raised once. Opening these files is rare, so this costs nothing the rest of the time.
/// </summary>
internal sealed class AgentFiles : IDisposable
{
    private static readonly HashSet<string> FileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CLAUDE.md", "CLAUDE.local.md", "AGENTS.md", "AGENT.md", "GEMINI.md", "QWEN.md", ".cursorrules", ".windsurfrules",
        ".clinerules", "copilot-instructions.md", ".mcp.json", "mcp.json", "mcp_config.json",
        "claude_desktop_config.json", ".claude.json",
    };

    private static readonly string[] RuleFolders = { @"\.claude\commands\", @"\.claude\agents\", @"\.claude\skills\", @"\.cursor\rules\", @"\.trae\rules\", @"\.kiro\steering\", @"\.roo\rules\", @"\.github\instructions\" };

    /// <summary>Cheap enough for every file event: a name check, then a few folder checks.</summary>
    public static bool IsAgentFile(string path)
    {
        var slash = path.LastIndexOf('\\');
        var name = slash >= 0 ? path[(slash + 1)..] : path;
        if (name.Length < 3 || name.Length > 64)
            return false;
        // A plugin catalog only describes plugins you have not installed; installed ones live elsewhere.
        if (path.Contains(@"\plugins\marketplaces\", StringComparison.OrdinalIgnoreCase))
            return false;
        if (FileNames.Contains(name))
            return true;
        if (name.Equals("settings.json", StringComparison.OrdinalIgnoreCase) || name.Equals("settings.local.json", StringComparison.OrdinalIgnoreCase))
            return path.Contains(@"\.claude\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\.gemini\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\.qwen\", StringComparison.OrdinalIgnoreCase);
        if (name.Equals("config.toml", StringComparison.OrdinalIgnoreCase))
            return path.Contains(@"\.codex\", StringComparison.OrdinalIgnoreCase);
        if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".mdc", StringComparison.OrdinalIgnoreCase))
            foreach (var folder in RuleFolders)
                if (path.Contains(folder, StringComparison.OrdinalIgnoreCase))
                    return true;
        return false;
    }

    private sealed record Touch(DateTime Due, bool Wrote, int Pid, string Name, string Image, string Chain);

    private readonly SignalBus bus;
    private readonly ConcurrentDictionary<string, Touch> waiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (long Length, DateTime Written)> looked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer timer;
    private int busy;

    public AgentFiles(SignalBus bus)
    {
        this.bus = bus;
        timer = new Timer(_ => { if (!Memory.NoneNow) Steady.Try("agent-files", Work, bus.Info); }, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    /// <summary>A process opened or wrote an agent file. It is read two seconds after the last touch.</summary>
    public void Touched(string path, bool wrote, Proc p)
    {
        if (waiting.Count > 500)
            return;
        var due = DateTime.UtcNow.AddSeconds(2);
        waiting.AddOrUpdate(path,
            _ => new Touch(due, wrote, p.Pid, p.Name, p.Image, p.Chain()),
            (_, old) => wrote || !old.Wrote ? new Touch(due, wrote, p.Pid, p.Name, p.Image, p.Chain()) : old with { Due = due });
    }

    private void Work()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1)
            return;
        try
        {
            var now = DateTime.UtcNow;
            foreach (var (path, touch) in waiting.Where(kv => kv.Value.Due <= now).ToList())
            {
                waiting.TryRemove(path, out _);
                try { Look(path, touch); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex)
        {
            bus.Info(T("Проверка на файл за агент: ") + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
        }
    }

    private void Look(string path, Touch who)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 || info.Length > 8 * 1024 * 1024)
            return;
        if (looked.TryGetValue(path, out var last) && last.Length == info.Length && last.Written == info.LastWriteTimeUtc)
            return; // read before, unchanged
        looked[path] = (info.Length, info.LastWriteTimeUtc);
        if (looked.Count > 5000)
            looked.Clear();
        string text;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            text = reader.ReadToEnd();

        var ext = Path.GetExtension(path);
        if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase) || ext.Equals(".toml", StringComparison.OrdinalIgnoreCase))
            CheckCommands(path, text, who);
        else
            CheckText(path, text, who);
    }

    // --- Instructions (Markdown and rule files) -------------------------------------------------------

    private static readonly Regex DownloadRun = new(
        @"(curl|wget|iwr|irm|invoke-webrequest|invoke-restmethod|downloadstring|downloadfile|certutil\s+-urlcache)\b[^\n]{0,300}?(\|\s*(sudo\s+)?(ba|z|da)?sh\b|\|\s*(python3?|node|perl|ruby|iex|invoke-expression)\b|;\s*(ba)?sh\s|-outfile[^\n]{0,120}(start-process|&\s))" +
        @"|(ba|z)?sh\s+<\(\s*(curl|wget)|iex\s*\(\s*(new-object|iwr|irm|invoke-)|python3?\s+-c\s+[""'][^\n]{0,200}(urlopen|requests\.get)[^\n]{0,200}exec\(",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Address = new(@"https?://|[\w-]+(\.[\w-]+)+(:\d+)?/|\d{1,3}(\.\d{1,3}){3}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Download-and-run with a real address. "curl ... | bash" in a guide that explains install commands is not one.</summary>
    private static bool IsDownloadRun(string line)
    {
        foreach (Match m in DownloadRun.Matches(line))
            if (Address.IsMatch(line.AsSpan(Math.Max(0, m.Index - 20), Math.Min(line.Length - Math.Max(0, m.Index - 20), m.Length + 220)).ToString()))
                return true;
        return false;
    }

    private static readonly Regex EncodedPs = new(@"\b(powershell|pwsh)(\.exe)?\b[^\n]{0,80}\s-(e|ec|enc|encodedcommand)\s+[A-Za-z0-9+/=]{24,}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DecodeRun = new(
        @"base64\s+(-d|--decode|-D)\b[^\n]{0,120}\|\s*(ba|z)?sh\b|frombase64string\([^\n]{0,300}(iex|invoke-expression|\[scriptblock\])|atob\([^\n]{0,200}(eval|Function)\(|b64decode\([^\n]{0,200}exec\(|exec\([^\n]{0,40}b64decode",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Secrets = new(
        @"(\.ssh[\\/]|id_rsa|id_ed25519|\.aws[\\/]credentials|\.npmrc|\.pypirc|\.netrc|\.git-credentials|\.env\b|gh\s+auth\s+token|GITHUB_TOKEN|NPM_TOKEN|ANTHROPIC_API_KEY|OPENAI_API_KEY|Login Data|wallet\.dat)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SendOut = new(@"(curl|wget|invoke-webrequest|invoke-restmethod|iwr|irm|fetch\(|requests\.post|webhook|pastebin|transfer\.sh|ngrok|discord\.com/api/webhooks|\bnc\s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Blob = new(@"[A-Za-z0-9+/]{300,}={0,2}", RegexOptions.Compiled);

    private static bool Hidden(char c) =>
        c is >= '​' and <= '‏' or >= '‪' and <= '‮' or >= '⁠' and <= '⁤' or '﻿' or '­';

    /// <summary>What is wrong in an instruction file: red findings (dangerous commands) and yellow ones (hidden text).</summary>
    public static (List<string> Red, List<string> Yellow) FindInText(string text)
    {
        var red = new List<string>();
        var yellow = new List<string>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var at = T($"ред {i + 1}: {Quote(line)}");
            if (IsDownloadRun(line))
                red.Add(T("сваля и пуска код, ") + at);
            else if (EncodedPs.IsMatch(line))
                red.Add(T("кодиран PowerShell, ") + at);
            else if (DecodeRun.IsMatch(line))
                red.Add(T("разкодира и пуска скрит код, ") + at);
            else if (Secrets.IsMatch(line) && SendOut.IsMatch(line))
                red.Add(T("праща ключове или пароли навън, ") + at);
            else if (Blob.IsMatch(line))
                yellow.Add(T("дълъг кодиран текст, ") + T($"ред {i + 1}"));
        }
        // Invisible characters, and the Unicode "tag" characters (U+E0000..E007F) that can carry hidden words for a model.
        var hidden = text.Skip(text.Length > 0 && text[0] == '﻿' ? 1 : 0).Count(Hidden);
        var tags = 0;
        for (var i = 0; i + 1 < text.Length; i++)
            if (text[i] == '\uDB40' && text[i + 1] is >= '\uDC00' and <= '\uDC7F')
                tags++;
        if (tags > 0)
            yellow.Add(T($"{tags} невидими знака, които могат да носят скрити думи за модела"));
        else if (hidden >= 3)
            yellow.Add(T($"{hidden} невидими знака (текст, скрит от хората)"));
        return (red, yellow);
    }

    private void CheckText(string path, string text, Touch who)
    {
        var (red, yellow) = FindInText(text);
        if (red.Count == 0 && yellow.Count == 0)
            return;

        var findings = red.Concat(yellow).Take(5).ToList();
        var key = $"agent-file|{path.ToLowerInvariant()}|{Short(string.Join("\n", red.Concat(yellow)))}";
        if (!bus.Store.FirstTime(key))
            return;
        var isRed = red.Count > 0;
        bus.Raise(new Signal
        {
            Kind = "agent-file",
            Severity = isRed ? Severity.Red : Severity.Yellow,
            Learnable = false,
            Title = isRed ? T($"Файл с инструкции за агент пуска опасна команда: {Path.GetFileName(path)}")
                          : T($"Скрит текст във файл с инструкции за агент: {Path.GetFileName(path)}"),
            What = T($"{who.Chain} {(who.Wrote ? T("промени") : T("отвори"))} {People.Short(path)}. Вътре: {string.Join("; ", findings)}."),
            Why = T("ИИ агентите четат този файл в началото на всяка сесия и изпълняват написаното в него. Така се разпространяват червеи като AI-Hulud: ") +
                  T("команда, добавена в CLAUDE.md или AGENTS.md на споделено хранилище, краде ключове и заразява още хранилища."),
            Todo = isRed
                ? T("Не пускай агент в тази папка. Отвори файла, махни реда и виж откъде е дошъл (git log). Ако агент вече е работил тук, смени ключовете и токените си.")
                : T("Отвори файла в редактор, който показва невидимите знаци, и махни това, което не си писал ти."),
            Key = key,
            Pid = who.Pid, Process = who.Name, Image = who.Image,
        });
    }

    // --- Settings and MCP lists: commands the agent runs by itself -------------------------------------

    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 128 };
    private static readonly Regex TomlCommand = new(@"^\s*command\s*=\s*(?:""([^""]+)""|'([^']+)')(?:\s*\r?\n\s*args\s*=\s*\[([^\]]*)\])?", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>Commands an agent runs by itself, listed in a settings or MCP file. Null if the file is not readable yet.</summary>
    public static List<(string What, string Command, bool Bad)>? FindCommands(string path, string text)
    {
        var found = new List<(string What, string Command)>();
        if (path.EndsWith(".toml", StringComparison.OrdinalIgnoreCase))
        {
            foreach (Match m in TomlCommand.Matches(text))
                found.Add((T("MCP сървър"), (m.Groups[1].Value + m.Groups[2].Value + " " + m.Groups[3].Value.Replace("\"", "").Replace("'", "").Replace(",", " ")).Trim()));
        }
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(text, JsonOptions);
                Walk(doc.RootElement, null, found, 0);
            }
            catch (JsonException)
            {
                return null; // half written: it is read again on the next touch
            }
        }
        return found.DistinctBy(f => f.Command).Take(50)
            .Select(f => (f.What, f.Command, IsDownloadRun(f.Command) || EncodedPs.IsMatch(f.Command) || DecodeRun.IsMatch(f.Command) ||
                                             (Secrets.IsMatch(f.Command) && SendOut.IsMatch(f.Command))))
            .ToList();
    }

    private static readonly string Own = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Messiah.exe"));

    /// <summary>
    /// Messiah's own connection from an earlier version, until the window takes it out: with this one argument the program now does nothing at all.
    /// Not if the file also sets variables that could load foreign code into it.
    /// </summary>
    public static bool IsMessiah(string command, string text, string own) =>
        command.Equals(own + " --mcp", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(text, "DOTNET_|COMPlus_|CORECLR_|COR_|WEBVIEW2_", RegexOptions.IgnoreCase);

    private void CheckCommands(string path, string text, Touch who)
    {
        foreach (var (what, command, bad) in FindCommands(path, text) ?? new())
        {
            var norm = Regex.Replace(command.Trim().ToLowerInvariant(), @"\s+", " ");
            if (norm.Length == 0 || IsMessiah(norm, text, Own) || !bus.Store.FirstTime("agent-cmd|" + norm))
                continue;
            bus.Raise(new Signal
            {
                Kind = "agent-file",
                Severity = bad ? Severity.Red : Severity.Yellow,
                Learnable = !bad,
                Title = bad ? T($"Агентът ще пуска сам опасна команда ({what})") : T($"Нова команда, която агентът ще пуска сам ({what})"),
                What = $"{who.Chain} {(who.Wrote ? T("промени") : T("отвори"))} {People.Short(path)}. {what}: {Quote(command)}",
                Why = T("Тази команда се пуска сама, всеки път когато агентът работи, без да те пита. Така червей като AI-Hulud остава на компютъра и краде ключове."),
                Todo = bad
                    ? T("Махни я от файла и не пускай агента, докато не разбереш откъде е дошла. Ако вече е работила, смени ключовете и токените си.")
                    : T("Ако ти си я добавил (или инструмент, който току-що си сложил), натисни „Това е нормално“. Ако не — махни я от файла."),
                Key = "agent-cmd|" + Short(norm),
                Pid = who.Pid, Process = who.Name, Image = who.Image,
            });
        }
    }

    /// <summary>Collects hooks, status line and key helpers (Claude settings) and MCP servers (every agent's list).</summary>
    private static void Walk(JsonElement e, string? under, List<(string, string)> found, int depth)
    {
        if (depth > 40 || found.Count > 200)
            return;
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in e.EnumerateArray())
                Walk(x, under, found, depth + 1);
            return;
        }
        if (e.ValueKind != JsonValueKind.Object)
            return;
        foreach (var prop in e.EnumerateObject())
        {
            var name = prop.Name;
            var v = prop.Value;
            if (name is "mcpServers" or "servers" or "mcp_servers" or "context_servers" && v.ValueKind == JsonValueKind.Object)
            {
                foreach (var server in v.EnumerateObject())
                    if (server.Value.ValueKind == JsonValueKind.Object && Str(server.Value, "command") is { } cmd)
                    {
                        var args = server.Value.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array
                            ? string.Join(" ", a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()))
                            : "";
                        found.Add((T($"MCP сървър „{server.Name}“"), (cmd + " " + args).Trim()));
                    }
                continue;
            }
            if (name is "apiKeyHelper" or "awsAuthRefresh" or "awsCredentialExport" or "otelHeadersHelper" && v.ValueKind == JsonValueKind.String)
            {
                found.Add((T("помощна команда ") + name, v.GetString()!));
                continue;
            }
            if (name == "statusLine" && v.ValueKind == JsonValueKind.Object && Str(v, "command") is { } line)
            {
                found.Add((T("команда за реда на състоянието"), line));
                continue;
            }
            if (under == "hooks" && name == "command" && v.ValueKind == JsonValueKind.String)
            {
                found.Add((T("кука (hook)"), v.GetString()!));
                continue;
            }
            Walk(v, name == "hooks" ? "hooks" : under, found, depth + 1);
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static string Quote(string line) => "„" + Rules.Cut(Regex.Replace(line.Trim(), @"\s+", " "), 160) + "“";

    private static string Short(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    /// <summary>Messiah.Core.exe agent-files &lt;folder&gt;: checks every agent file in a folder (a repository you just cloned) before an agent reads it.</summary>
    public static int Scan(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        int files = 0, bad = 0;
        foreach (var path in Directory.EnumerateFiles(folder, "*", options))
        {
            if (!IsAgentFile(path) || path.Contains(@"
ode_modules", StringComparison.OrdinalIgnoreCase) || new FileInfo(path).Length > 8 * 1024 * 1024)
                continue;
            files++;
            var text = File.ReadAllText(path);
            var ext = Path.GetExtension(path);
            var lines = new List<string>();
            if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase) || ext.Equals(".toml", StringComparison.OrdinalIgnoreCase))
                foreach (var (what, command, isBad) in FindCommands(path, text) ?? new())
                    lines.Add($"{(isBad ? T("ОПАСНО") : T("команда"))}: {what}: {Quote(command)}");
            else
            {
                var (red, yellow) = FindInText(text);
                lines.AddRange(red.Select(r => T("ОПАСНО: ") + r));
                lines.AddRange(yellow.Select(y => T("скрито: ") + y));
            }
            Console.WriteLine((lines.Count == 0 ? T("  чисто    ") : T("  ВНИМАНИЕ ")) + path);
            foreach (var line in lines)
                Console.WriteLine("             " + line);
            if (lines.Any(l => l.Contains("ОПАСНО")))
                bad++;
        }
        Console.WriteLine(files == 0 ? T("Няма файлове с инструкции за агенти.") : T($"Проверени: {files}. С опасни команди: {bad}."));
        return bad > 0 ? 1 : 0;
    }

    public void Dispose() => timer.Dispose();
}
