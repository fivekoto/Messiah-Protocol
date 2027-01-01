using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Messiah;

/// <summary>
/// Messiah no longer answers other AI programs. Where an earlier version is still in their lists of connections, this
/// takes it out; everything else in the file stays as it was.
/// </summary>
internal sealed class AiPrograms(string home, string roaming, string local)
{
    public static AiPrograms Mine() => new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The files that are here and may hold our entry.</summary>
    public List<string> All()
    {
        var files = new List<string>
        {
            Path.Combine(home, ".claude.json"), Path.Combine(roaming, "Claude", "claude_desktop_config.json"), Path.Combine(home, ".codex", "config.toml"),
            Path.Combine(home, ".cursor", "mcp.json"), Path.Combine(home, ".gemini", "settings.json"), Path.Combine(home, ".lmstudio", "mcp.json"),
        };
        // From the Store, Claude has its own copy of the Roaming folder.
        if (Directory.Exists(Path.Combine(local, "Packages")))
            files.AddRange(Directory.EnumerateDirectories(Path.Combine(local, "Packages"), "Claude_*").Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude", "claude_desktop_config.json")));
        return files.Where(File.Exists).ToList();
    }

    /// <summary>False: the file could not be changed now and still holds our entry.</summary>
    public static bool TakeOut(string file)
    {
        var fresh = file + ".messiah-new";
        try
        {
            for (var i = 0; i < 5; i++)
            {
                var old = File.ReadAllBytes(file);
                var bom = old is [0xEF, 0xBB, 0xBF, ..];
                var text = new System.Text.UTF8Encoding(false, true).GetString(old, bom ? 3 : 0, old.Length - (bom ? 3 : 0));
                if (!text.Contains("MESSIAH_MCP_TOKEN"))
                    return true;
                var changed = file.EndsWith(".toml", StringComparison.OrdinalIgnoreCase) ? Ours.Replace(text, "") : WithoutJson(text);
                if (changed == text)
                    return true;
                File.WriteAllText(fresh, changed, new System.Text.UTF8Encoding(bom));
                if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(old))
                    continue; // the program wrote to it meanwhile: again, from what is there now
                File.Move(fresh, file, overwrite: true);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { }
        finally
        {
            try { File.Delete(fresh); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    // Read strictly, so a file with something we do not understand is left alone.
    private static string WithoutJson(string text)
    {
        var all = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 256 })!.AsObject();
        if (all["mcpServers"] is not JsonObject list || list["messiah"]?["env"]?["MESSIAH_MCP_TOKEN"] == null)
            return text;
        list.Remove("messiah");
        var changed = all.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 256 });
        return changed.ReplaceLineEndings(text.Contains("\r\n") ? "\r\n" : "\n");
    }

    private static readonly Regex Ours = new(@"(?:\r?\n)*^[ \t]*\[mcp_servers\.messiah\][^\n]*(?:\n(?![ \t]*\[(?!mcp_servers\.messiah\.))[^\n]*)*", RegexOptions.Multiline | RegexOptions.Compiled);
}
