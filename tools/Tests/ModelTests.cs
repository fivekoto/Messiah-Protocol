using System.Net;
using System.Security.Cryptography;
using Messiah;

/// <summary>Finding, downloading and loading a model: a made-up server and made-up files, nothing from the internet.</summary>
internal static class ModelTests
{
    private const long Gb = 1L << 30;

    public static async Task Run(Action<string, bool> check)
    {
        var dir = Directory.CreateTempSubdirectory("messiah-models-").FullName;
        try
        {
            Suggest(check);
            Find(check, dir);
            await Get(check, dir);
            await NoStart(check, dir);
            await Leaving(check, dir);
            await Pieces(check);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void Suggest(Action<string, bool> check)
    {
        Room With(long card, long ram) => new(card * Gb, "card", ram * Gb, 20 * Gb);
        check("model: 16 GB card gets the 12B", Models.Best(With(16, 32))?.Id == "gemma-12b" && Models.Carried(With(16, 32)).All(o => o.Size < 12 * Gb) && Models.Carried(With(16, 32)).Any(o => o.Id == "qwen-9b"));
        check("model: 24 GB card gets the 26B", Models.Best(With(24, 32))?.Id == "gemma-26b" && Models.Carried(With(24, 32)).Any(o => o.Id == "qwen-27b"));
        check("model: 8 GB card gets the E4B", Models.Best(With(8, 16))?.Id == "gemma-e4b");
        check("model: no card, 16 GB memory gets the smallest", Models.Best(With(0, 16))?.Id == "gemma-e2b" && Models.Best(With(0, 24))?.Id == "gemma-e4b");
        check("model: too weak gets none", Models.Best(With(0, 8)) == null);
        check("model: room is checked", Models.Fits(5 * Gb, With(16, 32)) && !Models.Fits(14 * Gb, With(16, 32)));
        check("model: this computer's memory is read", Room.Now() is { Ram: > 0, Free: > 0 });
        check("model: every offer has a full fingerprint and a fixed version", Models.Offers.Append(Models.Runner).All(o => o.Sha.Length == 64 && o.Size > 0 && o.Url.StartsWith("https://") && !o.Url.Contains("/main/")));
    }

    private static void Find(Action<string, bool> check, string dir)
    {
        var place = Directory.CreateDirectory(Path.Combine(dir, "ai", "maker", "one")).FullName;
        void Make(string name)
        {
            using var f = File.Create(Path.Combine(place, name));
            f.Write("GGUF"u8);
        }
        Make("small.gguf");
        check("model: a tiny file is not a model to talk to", Models.Here([dir]).Count == 0);
        check("model: names that do not talk are left out", !Models.Talks("mmproj-x.gguf", Gb) && !Models.Talks("x-embedding-1.gguf", Gb) && !Models.Talks("x-00002-of-00003.gguf", Gb)
            && Models.Talks("x-00001-of-00003.gguf", Gb) && Models.Talks("example-12b.gguf", Gb));
        check("model: the file is known by its first letters", Models.IsModel(Path.Combine(place, "small.gguf")));
        try
        {
            var link = File.CreateSymbolicLink(Path.Combine(place, "link.gguf"), Path.Combine(place, "small.gguf"));
            check("model: a link has the size of the file behind it", Models.SizeOf(new FileInfo(link.FullName)) == 4);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("-     model: links need a right this account lacks"); }
        File.WriteAllText(Path.Combine(place, "text.gguf"), "hello");
        check("model: another file under that name is refused", !Models.IsModel(Path.Combine(place, "text.gguf")));
    }

    private static async Task Get(Action<string, bool> check, string dir)
    {
        var data = new byte[3_000_000];
        new Random(7).NextBytes(data);
        var ranges = new List<string>();
        var cut = true;
        var port = Free();
        using var web = new HttpListener();
        web.Prefixes.Add($"http://127.0.0.1:{port}/");
        web.Start();
        _ = Task.Run(async () =>
        {
            while (web.IsListening)
                try
                {
                    var c = await web.GetContextAsync();
                    var range = c.Request.Headers["Range"] ?? "";
                    lock (ranges) ranges.Add(range);
                    var from = range.Length > 0 ? int.Parse(range[6..].TrimEnd('-')) : 0;
                    c.Response.StatusCode = from > 0 ? 206 : 200;
                    c.Response.ContentLength64 = data.Length - from;
                    if (cut)
                    {
                        cut = false; // the line breaks in the middle
                        await c.Response.OutputStream.WriteAsync(data.AsMemory(from, 1_000_000));
                        await c.Response.OutputStream.FlushAsync();
                        await Task.Delay(300);
                        c.Response.Abort();
                        continue;
                    }
                    await c.Response.OutputStream.WriteAsync(data.AsMemory(from));
                    c.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException) { }
        });
        var file = Path.Combine(dir, "got", "m.gguf");
        var offer = new Models.Offer("x", "x", "m.gguf", $"http://127.0.0.1:{port}/m", data.Length, Convert.ToHexStringLower(SHA256.HashData(data)), 0, 0, "x");
        long last = 0;
        await Models.Download(offer, file, (have, _) => last = have, default);
        check("model: a broken download goes on from where it stopped", ranges.Count == 2 && ranges[0] == "" && ranges[1].StartsWith("bytes=") && ranges[1] != "bytes=0-");
        check("model: the whole file arrived", File.ReadAllBytes(file).AsSpan().SequenceEqual(data) && !File.Exists(file + ".part"));
        check("model: the check is told", last == -1);

        var other = Path.Combine(dir, "got", "other.gguf");
        var refused = false;
        try { await Models.Download(offer with { Sha = new string('0', 64) }, other, (_, _) => { }, default); }
        catch (InvalidOperationException) { refused = true; }
        check("model: a file with another fingerprint is deleted", refused && !File.Exists(other) && !File.Exists(other + ".part"));

        using var stop = new CancellationTokenSource();
        var stopped = false;
        try { await Models.Download(offer, other, (_, _) => stop.Cancel(), stop.Token); }
        catch (OperationCanceledException) { stopped = true; }
        var (own, name) = (Path.Combine(dir, "own"), Models.Offers[0].File);
        Directory.CreateDirectory(own);
        check("model: only what Messiah downloaded can be deleted", Models.Mine(Path.Combine(own, name), [own]) && !Models.Mine(Path.Combine(own, "mine.gguf"), [own])
            && !Models.Mine(Path.Combine(dir, name), [own]) && !Models.Mine(Path.Combine(own, "..", name), [own]) && !Models.Mine(name, [own]) && !Models.Mine("", [own]));
        check("model: nothing begun, no part", Models.Part(Models.Offers[0], [own]) == null);
        File.WriteAllText(Path.Combine(own, name + ".part"), "x");
        check("model: an unfinished download is found", Models.Part(Models.Offers[0], [own])?.Length == 1);
        check("model: a stopped download keeps its part", stopped && !File.Exists(other) && File.Exists(other + ".part"));
        web.Stop();
    }

    /// <summary>A program that ends at once: a calm error, nothing left running. (A real load: --load.)</summary>
    private static async Task NoStart(Action<string, bool> check, string dir)
    {
        using var engine = new Engine(() => Path.Combine(Environment.SystemDirectory, "where.exe"), TimeSpan.FromSeconds(1));
        var (said, told) = ("", false);
        try { using var use = await engine.Ready(Path.Combine(dir, "none.gguf"), () => told = true, default); }
        catch (InvalidOperationException ex) { said = ex.Message; }
        check("model: a failed load is told and leaves nothing", said.Contains("не се зареди") && told && engine.Loaded == null);
    }

    /// <summary>This very program in the place of the one that loads a model: says it is ready and waits. See Pretend.</summary>
    private static async Task Leaving(Action<string, bool> check, string dir)
    {
        using var engine = new Engine(() => Environment.ProcessPath!, TimeSpan.FromMinutes(5));
        var file = Path.Combine(dir, "pretend.gguf");
        async Task<bool> Gone() { for (var i = 0; i < 50 && engine.Loaded != null; i++) await Task.Delay(100); return engine.Loaded == null; }
        using (await engine.Ready(file, () => { }, default)) { }
        check("model: stays in memory after an answer", engine.Loaded == file && engine.Left > 200);
        engine.Leave();
        check("model: closing the window frees it at once", engine.Loaded == null);
        var use = await engine.Ready(file, () => { }, default);
        engine.Leave();
        check("model: not taken away under an answer", engine.Loaded == file);
        use.Dispose();
        check("model: freed as soon as the stopped answer has ended", await Gone());
        use = await engine.Ready(file, () => { }, default);
        engine.Leave();
        var again = await engine.Ready(file, () => { }, default); // the window is open again and something is asked
        use.Dispose();
        again.Dispose();
        await Task.Delay(300);
        check("model: asked again meanwhile, it stays", engine.Loaded == file);
        using var stop = new CancellationTokenSource();
        engine.Leave();
        Environment.SetEnvironmentVariable("MESSIAH_PRETEND_SLOW", "1");
        try
        {
            var slow = engine.Ready(file, () => { }, stop.Token);
            await Task.Delay(700);
            stop.Cancel();
            engine.Leave();
            try { (await slow).Dispose(); } catch (OperationCanceledException) { }
        }
        finally { Environment.SetEnvironmentVariable("MESSIAH_PRETEND_SLOW", null); }
        check("model: closed while it was loading, nothing stays", await Gone());
    }

    /// <summary>What the engine starts in the check above.</summary>
    public static void Pretend(string[] args)
    {
        if (Environment.GetEnvironmentVariable("MESSIAH_PRETEND_SLOW") != null) { Thread.Sleep(20_000); return; }
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, int.Parse(args[Array.IndexOf(args, "--port") + 1]));
        l.Start();
        _ = Task.Delay(30_000).ContinueWith(_ => Environment.Exit(0)); // never left behind
        while (true)
        {
            using var c = l.AcceptTcpClient();
            var s = c.GetStream();
            _ = s.Read(new byte[4096]);
            s.Write("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8);
        }
    }

    private static async Task Pieces(Action<string, bool> check)
    {
        static HttpResponseMessage Flow(string s) => new() { Content = new StringContent(s) };
        var seen = new List<Chat.Live>();
        var one = await Chat.Gathered(Flow("""
            data: {"choices":[],"prompt_progress":{"total":200,"cache":0,"processed":50}}

            data: {"model":"m","choices":[{"delta":{"role":"assistant","content":null}}]}
            data: {"model":"m","choices":[{"delta":{"content":"Здра"}}]}
            data: {"model":"m","choices":[{"delta":{"content":"вей"}}]}
            data: [DONE]
            """.Replace("            ", "")), seen.Add, default);
        var o = System.Text.Json.Nodes.JsonNode.Parse(one)!;
        check("model: an answer in pieces becomes one, and reading is told", o["choices"]![0]!["message"]!["content"]!.ToString() == "Здравей" && o["model"]!.ToString() == "m" && seen is [{ Kind: "read", Part: 0.25 }, ..]);
        var two = System.Text.Json.Nodes.JsonNode.Parse(await Chat.Gathered(Flow("""
            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"a","function":{"name":"signals","arguments":"{\"ho"}}]}}]}
            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"urs\":5}"}}]}}]}
            """.Replace("            ", "")), _ => { }, default))!["choices"]![0]!["message"]!["tool_calls"]![0]!;
        check("model: a question to the guard in pieces becomes one", two["id"]!.ToString() == "a" && two["function"]!["name"]!.ToString() == "signals" && two["function"]!["arguments"]!.ToString() == "{\"hours\":5}");
    }

    private static int Free()
    {
        using var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>By hand: --load llama-server.exe model.gguf. Loads for real, asks, waits for it to be freed.</summary>
    public static async Task Load(string exe, string model)
    {
        var size = Models.SizeOf(new FileInfo(model));
        var room = Room.Now();
        Console.WriteLine($"card {room.CardName} {room.Card / (double)Gb:0.0} GB, free memory {room.Free / (double)Gb:0.0} GB, needs {Models.Needs(size) / (double)Gb:0.0}, fits {Models.Fits(size, room)}, best {Models.Best(room)?.Name}");
        foreach (var m in Models.Here()) Console.WriteLine($"here: {m.Name} {m.Size / (double)Gb:0.0} GB");
        if (!Models.Fits(size, room)) return;
        using var engine = new Engine(() => exe, TimeSpan.FromSeconds(8));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using (var use = await engine.Ready(model, () => Console.WriteLine("loading"), default))
        {
            Console.WriteLine($"loaded in {clock.Elapsed.TotalSeconds:0.0} s, memory taken {(room.Free - Room.Now().Free) / (double)Gb:0.0} GB");
            using var http = new HttpClient();
            Console.WriteLine($"without the key: {(int)(await http.PostAsync(use.Url + "/chat/completions", new StringContent("{}"))).StatusCode}");
            var chat = new Chat((_, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(new System.Text.Json.Nodes.JsonObject()), _ => Task.FromResult(new System.Text.Json.Nodes.JsonObject()));
            var r = await chat.Ask(use.Url + "/chat/completions", Path.GetFileNameWithoutExtension(model), "Какво е защитна стена? Отговори с едно изречение.", null, "bg", _ => { }, use.Key, l => Console.WriteLine($"  {l.Kind} {l.Part:0.00} {l.Text.Length}"));
            Console.WriteLine($"left {engine.Left} s, took {engine.Took / (double)Gb:0.0} GB");
            Console.WriteLine($"{r.Model}, {r.Seconds} s: {r.Text}");
        }
        await Task.Delay(11000);
        Console.WriteLine($"after the quiet time: loaded = {engine.Loaded ?? "nothing"}, free memory {Room.Now().Free / (double)Gb:0.0} GB");
        using (await engine.Ready(model, () => { }, default)) { }
        Console.WriteLine($"loaded again, free memory {Room.Now().Free / (double)Gb:0.0} GB");
        clock.Restart();
        engine.Leave();
        Console.WriteLine($"window closed: loaded = {engine.Loaded ?? "nothing"} after {clock.Elapsed.TotalSeconds:0.0} s");
        await Task.Delay(1500);
        Console.WriteLine($"free memory {Room.Now().Free / (double)Gb:0.0} GB");
    }
}
