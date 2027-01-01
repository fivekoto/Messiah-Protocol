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
    private string ModelFile => cfg["modelFile"]?.GetValue<string>() ?? "";
    private string LocalModel => cfg["localModel"]?.GetValue<string>() ?? "";

    public JsonObject Settings() => new()
    {
        ["mode"] = Mode,
        ["localUrl"] = LocalUrl,
        ["localModel"] = LocalModel,
        ["modelFile"] = ModelFile,
        ["name"] = ModelFile.Length > 0 ? Path.GetFileNameWithoutExtension(ModelFile) : LocalModel.Length > 0 ? Chat.NameOf(LocalModel, null) : LocalUrl,
        ["ready"] = Mode == "local" && (LocalUrl.Length > 0 || ModelFile.Length > 0),
        ["loaded"] = engine.Loaded != null,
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
            cfg.Remove("modelFile"); // one of the two answers, never both
        }
        if (a["localModel"]?.GetValue<string>() is { } model)
            cfg["localModel"] = model.Trim();
        Save();
        if (Mode == "off" || ModelFile.Length == 0)
            engine.LetGo();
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

    public async Task<JsonObject> Ask(string question, JsonObject? about, Action<string> progress, Action<JsonObject> live)
    {
        if (Mode == "off" || LocalUrl.Length == 0 && ModelFile.Length == 0)
            throw new InvalidOperationException(Say("Помощникът е изключен. Включи го в Настройки → Помощник."));
        if (ModelFile.Length > 0)
            return await AskOwn(question, about, progress, live);
        if (!IsLocal(LocalUrl))
            throw new InvalidOperationException(Say("Адресът не е на този компютър или в домашната мрежа."));
        if (Chat.Elsewhere(LocalModel))
            throw new InvalidOperationException(Say("Този модел не работи на компютъра ти, а в интернет. Избери друг."));
        var url = LocalUrl.TrimEnd('/');
        if (!url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            url += "/chat/completions";
        return Shown(await chat.Ask(url, LocalModel, question, about, Speech.Language, progress));
    }

    private static JsonObject Shown(Chat.Reply reply) => new()
        {
            ["text"] = reply.Text, ["model"] = reply.Model, ["seconds"] = reply.Seconds,
            ["steps"] = new JsonArray(reply.Steps.Select(x => (JsonNode)new JsonObject { ["what"] = x.What, ["facts"] = x.Facts }).ToArray()),
        };

    // --- A model that Messiah loads itself ------------------------------------------------------------------------

    private readonly Engine engine = new(() => Models.RunnerExe, TimeSpan.FromMinutes(5));
    private CancellationTokenSource? loading;

    private async Task<JsonObject> AskOwn(string question, JsonObject? about, Action<string> progress, Action<JsonObject> live)
    {
        var file = ModelFile;
        var name = Path.GetFileNameWithoutExtension(file);
        // The same model already runs in another program: it is not loaded twice.
        if (engine.Loaded == null && (await Chat.Find()).FirstOrDefault(f => Chat.NameOf(f.Model, null).Equals(name, StringComparison.OrdinalIgnoreCase)) is { } there)
            return Shown(await chat.Ask(there.Url + "/chat/completions", there.Model, question, about, Speech.Language, progress));
        if (!File.Exists(file))
            throw new InvalidOperationException(Say("Файлът на модела го няма. Избери друг."));
        if (!File.Exists(Models.RunnerExe))
            throw new InvalidOperationException(Say("Липсва програмата, която зарежда модела. Избери модела още веднъж."));
        var size = Models.SizeOf(new FileInfo(file));
        if (engine.Loaded != file && Room.Now() is var room && !Models.Fits(size, room))
            throw new InvalidOperationException(Say($"Паметта няма да стигне: за модела трябват около {Models.Needs(size) / 1073741824.0:0.0} GB, а свободни са {room.Free / 1073741824.0:0.0}. Затвори нещо голямо или избери по-малък модел."));
        loading?.Cancel();
        using var stop = loading = new CancellationTokenSource();
        try
        {
            System.Diagnostics.Stopwatch? clock = null;
            using var use = await engine.Ready(file, () =>
            {
                clock = System.Diagnostics.Stopwatch.StartNew();
                progress(Say("Зарежда модела"));
                // How long it took last time; the first time nobody knows.
                live(new JsonObject { ["kind"] = "load", ["seconds"] = cfg["loadFile"]?.ToString() == file ? (double?)cfg["loadSeconds"] ?? 0 : 0 });
            }, stop.Token);
            if (clock != null)
            {
                cfg["loadFile"] = file;
                cfg["loadSeconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
                try { Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                progress(Say("Чете фактите"));
            }
            return Shown(await chat.Ask(use.Url + "/chat/completions", name, question, about, Speech.Language, progress, use.Key,
                l => live(new JsonObject { ["kind"] = l.Kind, ["part"] = l.Part, ["text"] = l.Text })));
        }
        catch (OperationCanceledException) { throw new InvalidOperationException(Say("Спряно.")); }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(Lang.Pick(ex.Message, Speech.Language)); }
        finally { loading = null; }
    }

    /// <summary>What is in memory now and when it goes by itself.</summary>
    public JsonObject InMemory() => new() { ["name"] = engine.Loaded is { } f ? Path.GetFileNameWithoutExtension(f) : "", ["left"] = engine.Left, ["of"] = 300, ["took"] = engine.Took };

    /// <summary>Frees the memory at once, without waiting for the five minutes. False while an answer is being written.</summary>
    public Task<bool> LetGo() => Task.Run(() => { engine.LetGo(); return engine.Loaded == null; });

    /// <summary>One download at a time. It goes on while you look at something else.</summary>
    private sealed class Fetch
    {
        public readonly CancellationTokenSource Stop = new();
        public required string Name;
        public long Have, Total;
        public bool Done;
        public string Error = "";
    }

    private Fetch? fetch;

    /// <summary>Everything for choosing a model: what is here, what runs now, what can be downloaded and what this computer carries.</summary>
    public async Task<JsonObject> Home()
    {
        var running = Chat.Find();
        var (here, room) = await Task.Run(() => (Models.Here(), Room.Now()));
        var best = Models.Best(room);
        return new JsonObject
        {
            ["here"] = new JsonArray(here.Select(m => (JsonNode)new JsonObject { ["file"] = m.Path, ["name"] = m.Name, ["size"] = m.Size, ["mine"] = Models.Mine(m.Path), ["big"] = room.Card > 0 && Models.Needs(m.Size) > room.Card }).ToArray()),
            ["running"] = new JsonArray((await running).Select(f => (JsonNode)new JsonObject { ["url"] = f.Url, ["program"] = f.Program, ["model"] = f.Model, ["name"] = Chat.NameOf(f.Model, null) }).ToArray()),
            ["offers"] = new JsonArray(Models.Carried(room).Where(o => here.All(m => !Path.GetFileName(m.Path).Equals(o.File, StringComparison.OrdinalIgnoreCase)))
                .Select(o => (JsonNode)new JsonObject { ["id"] = o.Id, ["name"] = o.Name, ["size"] = o.Size, ["maker"] = o.Maker, ["best"] = o == best, ["part"] = Models.Part(o)?.Length ?? 0, ["folder"] = Models.Part(o)?.DirectoryName ?? Models.FolderFor(o.Size) }).ToArray()),
            ["weak"] = best == null, ["card"] = room.Card, ["cardName"] = room.CardName, ["ram"] = room.Ram,
            ["runner"] = File.Exists(Models.RunnerExe) ? 0 : Models.Runner.Size,
            ["chosen"] = ModelFile, ["fetch"] = State(),
        };
    }

    /// <summary>How far the download is; null when there is none. An error is told until the next one begins.</summary>
    public JsonObject? State() => fetch is not { } f ? null : new JsonObject { ["name"] = f.Name, ["have"] = f.Have, ["total"] = f.Total, ["done"] = f.Done, ["error"] = Lang.Pick(f.Error, Speech.Language) };

    /// <summary>A model that is here, by its file. The program that loads it is downloaded the first time.</summary>
    public void UseFile(string file)
    {
        if (!file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(file) || !Models.IsModel(file))
            throw new InvalidOperationException(Say("Този файл не е модел. Трябва файл .gguf."));
        Begin(async f => { await Runner(f); Choose(file); }, Models.Runner.Name);
    }

    /// <summary>One of the offered models, by its name here: the page cannot give an address.</summary>
    public void Get(string id)
    {
        var offer = Models.Offers.First(o => o.Id == id);
        var file = Path.Combine(Models.Part(offer)?.DirectoryName ?? Models.FolderFor(offer.Size), offer.File); // a stopped one goes on where it is
        Begin(async f =>
        {
            await Runner(f);
            f.Name = offer.Name;
            if (!File.Exists(file) || new FileInfo(file).Length != offer.Size)
                await Models.Download(offer, file, (have, total) => (f.Have, f.Total) = (have, total), f.Stop.Token);
            Choose(file);
        }, offer.Name);
    }

    /// <summary>Deletes a model that Messiah downloaded, or the unfinished part of one. Files of other programs are never touched.</summary>
    public async Task Delete(string file, string id)
    {
        if (fetch is { Done: false })
            throw new InvalidOperationException(Say("Вече се изтегля нещо. Изчакай го или го спри."));
        var part = Models.Offers.FirstOrDefault(o => o.Id == id) is { } offer ? Models.Part(offer)?.FullName : null;
        if (part == null && !Models.Mine(file))
            throw new InvalidOperationException(Say("Този файл не е изтеглен от Messiah. Изтрий го от програмата, която го е свалила."));
        if (part == null && engine.Loaded is { } now && now.Equals(file, StringComparison.OrdinalIgnoreCase) && !await LetGo())
            throw new InvalidOperationException(Say("Моделът отговаря в момента. Спри отговора и опитай пак."));
        try { File.Delete(part ?? file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new InvalidOperationException(Say("Друга програма ползва файла. Затвори я и опитай пак.")); }
        if (part == null && ModelFile.Equals(file, StringComparison.OrdinalIgnoreCase))
        {
            cfg.Remove("modelFile");
            Save();
        }
    }

    public void StopGet() => fetch?.Stop.Cancel();

    private void Begin(Func<Fetch, Task> work, string name)
    {
        if (fetch is { Done: false })
            throw new InvalidOperationException(Say("Вече се изтегля нещо. Изчакай го или го спри."));
        var f = fetch = new Fetch { Name = name };
        _ = Task.Run(async () =>
        {
            try { await work(f); }
            catch (OperationCanceledException) { f.Error = Lang.T("Спряно. Натисни пак, за да продължи оттам, докъдето е стигнало."); }
            catch (Exception ex) { f.Error = ex.Message; }
            finally { f.Done = true; }
        });
    }

    private static async Task Runner(Fetch f)
    {
        if (File.Exists(Models.RunnerExe))
            return;
        f.Name = Models.Runner.Name;
        var zip = Path.Combine(Models.Home, Models.Runner.File);
        await Models.Download(Models.Runner, zip, (have, total) => (f.Have, f.Total) = (have, total), f.Stop.Token);
        Models.Unpack(zip, Path.GetDirectoryName(Models.RunnerExe)!);
    }

    private void Choose(string file)
    {
        if (engine.Loaded is { } old && old != file)
            engine.LetGo();
        cfg["mode"] = "local";
        cfg["modelFile"] = file;
        cfg.Remove("localUrl");
        cfg.Remove("localModel");
        Save();
    }

    public void Stop() { loading?.Cancel(); chat.Stop(); }

    /// <summary>The window was closed: an answer nobody sees is stopped, and the video card gets its memory back at once.</summary>
    public void Closed()
    {
        try { Stop(); } catch (ObjectDisposedException) { } // it ended by itself just now
        _ = Task.Run(engine.Leave);
    }
    public void Forget() => chat.Forget();
}
