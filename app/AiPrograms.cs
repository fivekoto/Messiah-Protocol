using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Messiah;

/// <summary>
/// The AI programs of this user that can ask Messiah, and where each keeps its list of connections.
/// One press writes Messiah into that list or takes it out; everything else in the file stays as it was.
/// </summary>
internal sealed class AiPrograms(string home, string roaming, string local)
{
    public sealed record Program(string Id, string Name, string File, bool Found);

    /// <summary>The file could not be read or is being written: nothing was changed.</summary>
    public sealed class NotChanged(string file) : Exception(file);

    public static AiPrograms Mine() => new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public List<Program> All()
    {
        Program One(string id, string name, string file, params string[] signs) => new(id, name, file, signs.Any(Path.Exists));
        string H(params string[] parts) => Path.Combine([home, .. parts]);
        // From the Store, Claude has its own copy of the Roaming folder.
        var desktop = Path.Combine(roaming, "Claude");
        if (Directory.Exists(Path.Combine(local, "Packages")))
            desktop = Directory.EnumerateDirectories(Path.Combine(local, "Packages"), "Claude_*").Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude")).FirstOrDefault(Directory.Exists) ?? desktop;
        return
        [
            One("claude-code", "Claude Code", H(".claude.json"), H(".claude.json")),
            One("claude-desktop", "Claude Desktop", Path.Combine(desktop, "claude_desktop_config.json"), desktop),
            One("codex", "ChatGPT (Codex)", H(".codex", "config.toml"), H(".codex")),
            One("cursor", "Cursor", H(".cursor", "mcp.json"), Path.Combine(local, "Programs", "cursor", "Cursor.exe")),
            One("gemini", "Gemini CLI", H(".gemini", "settings.json"), H(".gemini")),
            One("lmstudio", "LM Studio", H(".lmstudio", "mcp.json"), H(".lmstudio")),
        ];
    }

    public Program Get(string id) => All().First(p => p.Id == id);

    private static bool IsToml(Program p) => p.File.EndsWith(".toml", StringComparison.OrdinalIgnoreCase);

    public static bool Connected(Program p, string? token)
    {
        if (string.IsNullOrEmpty(token))
            return false;
        try
        {
            if (!File.Exists(p.File))
                return false;
            var text = File.ReadAllText(p.File);
            return IsToml(p) ? Ours.Match(text) is { Success: true } m && m.Value.Contains(token) : (Parse(text)["mcpServers"]?["messiah"]?["env"]?[Variable] as JsonValue)?.ToString() == token;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    }

    private const string Variable = "MESSIAH_MCP_TOKEN";

    public static void Connect(Program p, string command, string token) => Change(p, text => IsToml(p) ? WithToml(text, command, token) : WithJson(text, command, token, p.Id));
    public static void Disconnect(Program p) => Change(p, text => IsToml(p) ? Ours.Replace(text, "") : WithoutJson(text));

    private static void Change(Program p, Func<string, string> change)
    {
        var fresh = p.File + ".messiah-new";
        try
        {
            for (var i = 0; i < 5; i++)
            {
                var old = File.Exists(p.File) ? File.ReadAllBytes(p.File) : null;
                var bom = old is [0xEF, 0xBB, 0xBF, ..];
                var text = old == null ? "" : new System.Text.UTF8Encoding(false, true).GetString(old, bom ? 3 : 0, old.Length - (bom ? 3 : 0));
                var changed = change(text);
                if (changed == text)
                    return;
                Directory.CreateDirectory(Path.GetDirectoryName(p.File)!);
                File.WriteAllText(fresh, changed, new System.Text.UTF8Encoding(bom));
                if (!(File.Exists(p.File) ? File.ReadAllBytes(p.File) : null).AsSpan().SequenceEqual(old))
                    continue; // the program wrote to it meanwhile: again, from what is there now
                if (old != null && !File.Exists(p.File + ".before-messiah"))
                    File.WriteAllBytes(p.File + ".before-messiah", old);
                File.Move(fresh, p.File, overwrite: true);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { }
        finally
        {
            try { File.Delete(fresh); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        throw new NotChanged(p.File);
    }

    // --- JSON: read strictly, so a file with something we do not understand is left alone ---

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Parse(string text) => string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 256 })!.AsObject();

    private static string Write(JsonObject all, string like)
    {
        var text = all.ToJsonString(new JsonSerializerOptions(Pretty) { MaxDepth = 256 });
        return like.Contains("\r\n") ? text.ReplaceLineEndings("\r\n") : text.ReplaceLineEndings("\n");
    }

    private static string WithJson(string text, string command, string token, string id)
    {
        var all = Parse(text);
        if (all["mcpServers"] == null)
            all["mcpServers"] = new JsonObject();
        var entry = new JsonObject { ["command"] = command, ["args"] = new JsonArray("--mcp"), ["env"] = new JsonObject { [Variable] = token } };
        if (id == "claude-code")
            entry.Insert(0, "type", "stdio");
        all["mcpServers"]!.AsObject()["messiah"] = entry;
        return Write(all, text);
    }

    private static string WithoutJson(string text)
    {
        var all = Parse(text);
        return (all["mcpServers"] as JsonObject)?.Remove("messiah") == true ? Write(all, text) : text;
    }

    // --- TOML: only our own section is added or cut, the rest is not even read ---

    private static readonly Regex Ours = new(@"(?:\r?\n)*^[ \t]*\[mcp_servers\.messiah\][^\n]*(?:\n(?![ \t]*\[(?!mcp_servers\.messiah\.))[^\n]*)*", RegexOptions.Multiline | RegexOptions.Compiled);

    private static string WithToml(string text, string command, string token)
    {
        if (Regex.IsMatch(text, @"^[ \t]*mcp_servers[ \t]*[=.]|^[ \t]*\[mcp_servers\][ \t]*\r?$|\[mcp_servers\.[""']messiah", RegexOptions.Multiline))
            throw new ArgumentException("another way of writing the list");
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var rest = Ours.Replace(text, "").TrimEnd();
        return (rest.Length > 0 ? rest + nl + nl : "") + string.Join(nl, "[mcp_servers.messiah]", $"command = '{command}'", "args = ['--mcp']", $"env = {{ {Variable} = '{token}' }}", "");
    }
}
