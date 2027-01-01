using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Messiah.App;

/// <summary>
/// The advisor: explains a signal or a program in plain words. An advisor without hands: it only gets facts that
/// Messiah gathered, as quotes, and it cannot change anything. Off by default, it speaks only when you ask.
/// Only a model on this computer or in the home network: nothing about you goes to an AI on the internet.
/// </summary>
internal sealed class Advisor
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Messiah");
    private static readonly string File_ = Path.Combine(Folder, "ai.json");
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly CoreClient core;
    private readonly Chat chat;
    private JsonObject cfg;

    public Advisor(CoreClient core)
    {
        this.core = core;
        cfg = Load();
        chat = new Chat(async (op, args) => Data(await core.Call(op, args))?.DeepClone(), about => Gather(core, about));
    }

    // --- Settings -------------------------------------------------------

    public static JsonObject Load()
    {
        try { return JsonNode.Parse(File.ReadAllText(File_))!.AsObject(); }
        catch { return new JsonObject(); }
    }

    private void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(File_, cfg.ToJsonString(Pretty));
    }

    private string Mode => cfg["mode"]?.ToString() == "local" ? "local" : "off";
    private string LocalUrl => cfg["localUrl"]?.GetValue<string>() ?? "";
    private string LocalModel => cfg["localModel"]?.GetValue<string>() ?? "";

    public JsonObject Settings() => new()
    {
        ["mode"] = Mode,
        ["localUrl"] = LocalUrl,
        ["localModel"] = LocalModel,
    };

    public void Change(JsonObject a)
    {
        if (a["mode"]?.GetValue<string>() is { } mode)
            cfg["mode"] = mode == "local" ? mode : "off";
        if (a["localUrl"]?.GetValue<string>() is { } url)
        {
            url = url.Trim();
            if (url.Length > 0 && !IsLocal(url))
                throw new InvalidOperationException(Say("Адресът не е на този компютър или в домашната мрежа."));
            cfg["localUrl"] = url;
        }
        if (a["localModel"]?.GetValue<string>() is { } model)
            cfg["localModel"] = model.Trim();
        Save();
    }

    /// <summary>
    /// Until 2.0.13 the advisor could also ask an AI on the internet, and AI programs could ask Messiah (MCP). Both are
    /// gone: the kept key and token are deleted, and Messiah is taken out of the connection lists it was in.
    /// </summary>
    public static void ForgetCloud()
    {
        var c = Load();
        if (!new[] { "key", "claudeModel", "mcpOn", "mcpToken" }.Any(c.ContainsKey) && c["mode"]?.ToString() is null or "off" or "local")
            return;
        var all = true;
        foreach (var program in AiPrograms.Mine().All())
            all &= AiPrograms.TakeOut(program);
        foreach (var old in new[] { "key", "claudeModel", "mcpToken" })
            c.Remove(old);
        if (c["mode"]?.ToString() != "local")
            c["mode"] = "off";
        if (all)
            c.Remove("mcpOn");
        else
            c["mcpOn"] = false; // a list was being written: once more at the next start
        File.WriteAllText(File_, c.ToJsonString(Pretty));
    }

    /// <summary>Only this computer or the home network: http://127.0.0.1:1234/v1, http://192.168.1.5:11434/v1.</summary>
    private static bool IsLocal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return false;
        if (u.IsLoopback || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!IPAddress.TryParse(u.Host, out var ip))
            return false;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
               (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168));
    }

    // --- Gathering the facts -------------------------------------------------------------------------------------

    /// <summary>The facts about a signal or a program: from the guard, plus what the window can see with your rights.</summary>
    public static async Task<JsonObject> Gather(CoreClient core, JsonObject a)
    {
        var pack = new JsonObject();
        JsonNode? program;
        if (a["report"] is JsonValue)
        {
            // A whole period: the grouped signals are the facts; no single program to look at.
            pack["messiahReport"] = Data(await core.Call("report", new JsonObject { ["hours"] = a["report"]!.GetValue<int>() }))?.DeepClone();
            return pack;
        }
        if (a["startup"] is JsonObject entry)
        {
            // An entry of the start-up view: what starts, from where, signed by whom, and what Messiah noted.
            pack["startupEntry"] = entry.DeepClone();
            if (entry["file"]?.GetValue<string>() is { Length: > 3 } file && file.Contains('\\'))
                pack["file"] = Facts.FileProfile(file);
            if (Facts.ScriptFromCommand(entry["command"]?.GetValue<string>()) is { } startScript)
                pack["script"] = Facts.ScriptSummary(startScript);
            return pack;
        }
        if (a["signal"] is JsonValue)
        {
            var reply = await core.Call("aiSignal", new JsonObject { ["id"] = a["signal"]!.GetValue<long>() });
            var data = Data(reply) as JsonObject ?? throw new InvalidOperationException(Say("Няма такъв сигнал."));
            if (data["signal"] is JsonObject s)
            {
                foreach (var drop in new[] { "acked", "learned" })
                    s.Remove(drop);
                if (s["facts"]?.GetValue<string>() is { } f)
                    try { s["facts"] = JsonNode.Parse(f); } catch { }
            }
            pack["messiahSignal"] = data["signal"]?.DeepClone();
            pack["rule"] = data["rule"]?.DeepClone();
            pack["markedNormal"] = data["normal"]?.DeepClone();
            pack["around"] = data["around"]?.DeepClone();
            program = data["program"]?.DeepClone();
        }
        else
        {
            var args = new JsonObject { ["pid"] = a["pid"]?.DeepClone(), ["start"] = a["start"]?.DeepClone(), ["image"] = a["image"]?.DeepClone() };
            program = Data(await core.Call("aiProgram", args))?.DeepClone();
        }
        pack["program"] = program;
        var story = program?["story"] as JsonObject;
        var image = story?["image"]?.GetValue<string>() ?? pack["messiahSignal"]?["image"]?.GetValue<string>() ?? a["image"]?.GetValue<string>();
        if (!string.IsNullOrEmpty(image) && image.Contains('\\'))
            pack["file"] = Facts.FileProfile(image);
        if (Facts.ScriptFromCommand(story?["command"]?.GetValue<string>()) is { } script)
            pack["script"] = Facts.ScriptSummary(script);
        if (story?["sentTo"] is JsonArray sent && sent.Count > 0)
        {
            var hosts = new JsonArray();
            foreach (var x in sent.Take(3))
            {
                if (x?["where"]?.GetValue<string>() is not { Length: > 0 } where)
                    continue;
                var profile = await Facts.HostProfile(where);
                // The name the program itself asked Windows for, just before it connected.
                if (profile is JsonObject o && x["name"]?.GetValue<string>() is { Length: > 0 } asked)
                    o["nameTheProgramAskedFor"] = asked;
                hosts.Add(profile);
            }
            pack["addresses"] = hosts;
        }
        return pack;
    }

    public static JsonNode? Data(JsonObject reply) =>
        reply["ok"]?.GetValue<bool>() == true ? reply["data"]
        : reply["offline"]?.GetValue<bool>() == true
            ? throw new InvalidOperationException(Say("Пазачът не отговаря. Работи ли услугата Messiah? (Той отговаря само на Messiah.exe от Program Files.)"))
            : throw new InvalidOperationException(reply["error"]?.GetValue<string>() ?? Say("Пазачът не отговаря."));

    // --- Asking -------------------------------------------------------------------------------------------------------

    public async Task<JsonObject> Ask(string question, JsonObject? about, Action<string> progress)
    {
        if (Mode == "off" || LocalUrl.Length == 0)
            throw new InvalidOperationException(Say("Помощникът е изключен. Включи го в Настройки → Помощник."));
        if (!IsLocal(LocalUrl))
            throw new InvalidOperationException(Say("Адресът не е на този компютър или в домашната мрежа."));
        if (Chat.Elsewhere(LocalModel))
            throw new InvalidOperationException(Say("Този модел не работи на компютъра ти, а в интернет. Избери друг."));
        var url = LocalUrl.TrimEnd('/');
        if (!url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            url += "/chat/completions";
        var reply = await chat.Ask(url, LocalModel, question, about, Speech.Language, progress);
        return new JsonObject
        {
            ["text"] = reply.Text, ["model"] = reply.Model, ["seconds"] = reply.Seconds,
            ["steps"] = new JsonArray(reply.Steps.Select(x => (JsonNode)new JsonObject { ["what"] = x.What, ["facts"] = x.Facts }).ToArray()),
        };
    }

    public void Stop() => chat.Stop();
    public void Forget() => chat.Forget();

    /// <summary>The models that run on this computer now, so nobody has to know an address.</summary>
    public static async Task<JsonArray> Find() => new((await Chat.Find()).Select(f => (JsonNode)new JsonObject { ["url"] = f.Url, ["program"] = f.Program, ["model"] = f.Model }).ToArray());
}
