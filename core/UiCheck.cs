using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Messiah.Core;

/// <summary>
/// The check before a release: the real guard code on a throw-away folder with a few made-up signals, and the
/// window's pages opened one by one in a hidden browser. Every error a page shows, or throws, fails the check.
/// Nothing on this computer is watched or changed.
/// </summary>
internal static class UiCheck
{
    private static readonly bool Verbose = Environment.GetEnvironmentVariable("MESSIAH_CHECK_VERBOSE") == "1";

    public static int Run(string uiDir, string? only = null, string? look = null)
    {
        uiDir = Path.GetFullPath(uiDir);
        if (!File.Exists(Path.Combine(uiDir, "index.html")))
        {
            Console.WriteLine("Няма index.html в " + uiDir);
            return 2;
        }
        var edge = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), @"Microsoft\Edge\Application\msedge.exe")).FirstOrDefault(File.Exists);
        if (edge == null)
        {
            Console.WriteLine("Няма Edge за проверката.");
            return 2;
        }
        var temp = Path.Combine(Path.GetTempPath(), "messiah-ui-check-" + Guid.NewGuid().ToString("N")); // a process number comes back, and with it what an earlier check left
        Directory.CreateDirectory(temp);
        Paths.UseTestFolder(Path.Combine(temp, "data"));
        CoreService? core = null;
        try
        {
            core = new CoreService(new Options(NoEtw: true));
            var output = Console.Out;
            Console.SetOut(TextWriter.Null); // the made-up signals are not news
            Seed(core);
            Console.SetOut(output);
            // Both looks in both languages; one of them by itself too, so that all can be checked at the same time.
            var (worst, first) = (0, true);
            foreach (var lang in only != null ? new[] { only } : new[] { "bg", "en" })
                foreach (var one in look != null ? new[] { look } : new[] { "picture", "menu" })
                {
                    if (!first)
                    {
                        // The round before has looked at everything; this one needs something new to look at.
                        var program = "python.exe";
                        core.Store.AddSignal(new Signal
                        {
                            Time = DateTime.Now, Kind = "leak", Severity = Severity.Red, Title = T($"{program} изнася данни"), What = "", Why = "", Todo = "",
                            Key = @"leak|c:\test\python.exe|Red|now|C:\Test\Documents\Work", Process = program, Image = @"C:\Test\" + program,
                        }, false);
                    }
                    first = false;
                    worst = Math.Max(worst, Serve(core, uiDir, edge, temp, lang, one));
                }
            return worst;
        }
        finally
        {
            core?.Bus.CloseLog(); // an open file would keep the folder
            core?.Store.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static void Seed(CoreService core)
    {
        var facts = new Dictionary<string, string> { ["пуснат от"] = "explorer.exe → claude.exe", ["ИИ инструмент"] = "claude.exe" };
        // Values as in real signals: known only when it runs.
        static string N(string value) => value;
        Signal S(string kind, Severity sev, string title, string proc, int minutesAgo, Replay? again = null) => new()
        {
            Time = DateTime.Now.AddMinutes(-minutesAgo), Kind = kind, Severity = sev, Title = title,
            What = title + ".", Why = T("Така изглежда кражба на данни: първо четене на лични файлове, после изпращане навън."), Todo = T("Нищо, ако я познаваш."), Key = $"{kind}|{proc}|{minutesAgo}",
            Pid = 1000 + minutesAgo, Process = proc, Image = @"C:\Test\" + proc, Facts = facts, Replay = again,
        };
        DateTime At(int seconds) => DateTime.Now.AddSeconds(seconds - 240);
        var leak = new Replay
        {
            Chain = { new("agent.exe", @"C:\Test\agent.exe", At(-600)), new("python.exe", @"C:\Test\python.exe", At(0)) },
            Steps =
            {
                new(At(5), "open", "python.exe", T("Документи") + @"\Work", 1, File: "plan.docx"), new(At(9), "open", "python.exe", T("Документи") + @"\Work", 40, File: "a.txt"),
                new(At(15), "open", "python.exe", ".env", 1, File: ".env", Secret: true),
                new(At(30), "send", "python.exe", "files.example.net (203.0.113.5:443)", Bytes: 900_000), new(At(50), "send", "python.exe", "files.example.net (203.0.113.5:443)", Bytes: 1_500_000),
            },
            To = { new("files.example.net", 2_400_000) }, Told = At(60),
        };
        foreach (var s in new[]
        {
            S("leak", Severity.Red, T($"{N("python.exe")} изнася данни"), "python.exe", 3, leak),
            S("scan", Severity.Yellow, T($"Някой от интернет търси пароли в сървъра ти ({N("python.exe")})"), "python.exe", 50),
            S("camera", Severity.Yellow, T($"{N("Claude")} използва {N("микрофона")}"), "claude.exe", 200),
            S("agent-file", Severity.Red, T($"Файл с инструкции за агент пуска опасна команда: {N("CLAUDE.md")}"), "node.exe", 1500),
            S("first-net", Severity.Gray, T($"{N("curl.exe")} излезе в интернет за първи път"), "curl.exe", 3000),
        })
            core.Bus.Raise(s);
        // One AI job: a key and a big deletion are worth a look, the same key read again is not.
        foreach (var (kind, key, ago) in new[] { ("secret", "a.exe|SSH", 15), ("secret", "b.exe|SSH", 14), ("secret", "c.exe|SSH", 13), ("mass-change", "a.exe", 12), ("secret", "d.exe|SSH", 11), ("secret", "e.exe|SSH", 10) })
            core.Bus.Raise(new()
            {
                Time = DateTime.Now.AddMinutes(-ago), Kind = kind, Severity = Severity.Red, Title = T($"{N("python.exe")} отвори {N("id_rsa")}"), What = T($"{N("python.exe")} отвори {N("id_rsa")}"), Why = "", Todo = T("Нищо, ако я познаваш."),
                Key = kind + "|" + key, Pid = 1, Process = "a.exe", Image = @"C:\Test\a.exe", Facts = new(facts) { ["работи в"] = @"C:\Test\game" },
            });
        core.Store.SetState("usbDevices", "{\"WPD|USB\\\\A\":{\"Name\":\"Phone\",\"Kind\":\"phone\",\"First\":\"2026-12-01T10:00:00\",\"Last\":\"2026-12-20T10:00:00\",\"Left\":\"2026-12-20T11:00:00\"}}");
        for (var ago = 0; ago < 60; ago += 3)
            core.Store.AddTraffic(DateTime.Today.AddDays(-ago), new[]
            {
                (@"c:\test\python.exe", @"C:\Test\python.exe", 40_000_000L + ago, 900_000_000L, 1_000L, 2_000L),
                ("system", "System", 5_000L, 7_000L, 3_000_000L, 9_000_000L), ("", "", 100L, 0L, 0L, 0L),
            });
        for (var ago = 0; ago < 30; ago += 7)
            core.Store.AddLoad(DateTime.Today.AddDays(-ago).AddHours(3), new[]
            {
                (true, "", "", 3_600_000L), (true, @"c:\test\helper.exe", @"C:\Test\helper.exe", 1_800_000L * Environment.ProcessorCount), (true, "service|wuauserv", @"C:\Windows\System32\svchost.exe", 90_000L * Environment.ProcessorCount),
                (true, "service|Audiosrv,Dhcp,EventLog", @"C:\Windows\System32\svchost.exe", 40_000L * Environment.ProcessorCount), (false, "", "", 3_600_000L), (false, "system", "System", 70_000L * Environment.ProcessorCount),
            });
        core.Store.AddTalks(DateTime.Today, new[]
        {
            (@"c:\test\python.exe", "Example Cloud", "US", "", 30_000_000L, 800_000_000L), (@"c:\test\python.exe", "Example Mail", "BG", "metrics.example.net", 9_000L, 1_000L),
            (@"c:\test\python.exe", "", "", "", 500L, 0L), (@"c:\test\python.exe", "Example Hosting", "DE", "", 10_000L, 20_000L),
        });
        core.Store.AddAsks(DateTime.Today, new[] { (@"c:\test\python.exe", @"C:\Test\python.exe", "disk", 12L), (@"c:\test\python.exe", @"C:\Test\python.exe", "computer", 1L), (@"c:\test\python.exe", @"C:\Test\python.exe", "copied", 7L), (@"c:\test\helper.exe", @"C:\Test\helper.exe", "keys", 1L), ("", "", "processor", 2L) });
        var red = core.Store.LastSignalId();
        core.Store.AddAi(DateTime.Today, new[]
        {
            ("claude-code", "read", @"p:C:\Test\game", 40L), ("claude-code", "changed", @"m:C:\Test\Notes", 3L), ("claude-code", "sent", "Example AI|US", 5_000_000L), ("claude-code", "ran", "git.exe", 4L),
            ("claude-code", "signal", red.ToString(), 1L), (@"c:\test\marked.exe", "read", @"o:C:\Test", 1L), (@"C:\Test\helper.exe", "service", "Example AI|US", 900L),
        }, new Dictionary<string, long> { ["claude-code"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
        core.Config.Guards.Add(new GuardFolder { Path = @"C:\Test\Private" });
        core.Store.AddVisits(DateTime.Today, new[] { (@"c:\test\private", @"c:\windows\explorer.exe", 3L, DateTime.Now) });
        core.Etw.Visits.Count(@"C:\Test\Private", @"C:\Windows\explorer.exe", @"C:\Test\Private\paper.pdf", DateTime.Now);
        Mails.Ask = _ => (System.Net.HttpStatusCode.OK, """
            {"BreachesSummary":{"site":"Old;Shop"},"ExposedBreaches":{"breaches_details":[{"breach":"Old","domain":"old.example.org","xposed_date":"2019","verified":"Yes","xposed_data":"Email addresses"},
             {"breach":"Shop","domain":"shop.example.net","xposed_date":"2024","verified":"Yes","xposed_data":"Email addresses;Passwords"}]}}
            """);
        Sites.Install("""
            [{"Name":"A","Title":"Example","Domain":"example.com","BreachDate":"2024-05-12","DataClasses":["Passwords","Email addresses"],"IsVerified":true},
             {"Name":"B","Title":"Example Shop","Domain":"shop.example.net","BreachDate":"2020-01-01","DataClasses":["Phone numbers"],"IsVerified":true}]
            """, least: 2);
        Sites.Add(core.Store, "https://www.Example.com/login");
        Sites.Add(core.Store, "calm.test");
        // Two programs at work, for the living start page.
        core.Etw.Started(5001, 0, @"C:\Test\python.exe", "python.exe", DateTime.Now, isNew: true);
        core.Etw.OnReceive(5001, IPAddress.Parse("203.0.113.5"), null, 50_000);
        core.Etw.OnSend(5001, "203.0.113.5", 443, 9_000);
        core.Etw.Started(5002, 0, @"C:\Other\python.exe", "python.exe", DateTime.Now, isNew: true);
        core.Etw.OnSend(5002, "203.0.113.6", 443, 5_000);
        for (var piece = 0; piece < 3; piece++)
            core.Store.AddTimes(Traffic.SlotOf(DateTime.UtcNow) - piece, new[] { new Times(@"c:\test\python.exe", @"C:\Test\python.exe", 5_000, 90_000, 2, 1, 0, 0) });
        // A router and two devices of a made-up network, one of them new.
        core.Store.SetState("look:gateway", "{\"router|Home|192.0.2.1\":\"02-00-5E-10-00-01\"}");
        core.Store.FirstTime("lan|Home|00-00-5E-00-53-02");
        core.Store.FirstTime("lan|Home|00-00-5E-00-53-03");
        core.Store.AddSignal(new Signal { Time = DateTime.Now, Kind = "lan-device", Severity = Severity.Yellow, Title = T("Ново устройство в мрежата"), What = "", Why = "", Todo = "", Key = "lan-device|Home|00-00-5E-00-53-03" }, false);
        core.Store.AddStory(1003, @"C:\Test\python.exe", T($"── История: {N("python.exe")} ({N("1003")}) {T("приключи")} ──") + "\n" + T($"   Изпрати:   {N("1 KB")} към {N("github.com")}"));
    }

    private static int Serve(CoreService core, string uiDir, string edge, string temp, string lang, string look)
    {
        // Only this computer can reach it (127.0.0.1), on a port Windows picks.
        var http = new TcpListener(IPAddress.Loopback, 0);
        http.Start();
        var port = ((IPEndPoint)http.LocalEndpoint).Port;
        var done = new TaskCompletionSource<JsonObject>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await http.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(() => { using (client) try { Talk(client, core, uiDir, done); } catch { } });
            }
        });
        // A new browser profile imports passwords and cookies from the other browsers on its first run. The
        // "First Run" mark says that has happened, so the hidden browser never opens anyone's browser data.
        var profile = Path.Combine(temp, "edge-" + lang + look);
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "First Run"), "");
        using var browser = Process.Start(new ProcessStartInfo(edge)
        {
            ArgumentList = { "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--enable-logging=stderr",
                             "--disable-sync", "--disable-extensions", "--disable-background-networking", "--disable-component-update",
                             "--disable-features=msImportOnFirstRun,AutoImportAtFirstRun,msEdgeOnRampImport",
                             "--user-data-dir=" + profile, $"http://localhost:{port}/index.html?live&check&lang={lang}&look={look}" },
            UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
        })!;
        browser.ErrorDataReceived += (_, e) => { if (Verbose && e.Data?.Contains("CONSOLE") == true) Console.Error.WriteLine("  " + e.Data); };
        browser.BeginErrorReadLine();
        browser.BeginOutputReadLine();
        var finished = done.Task.Wait(TimeSpan.FromSeconds(120));
        try { browser.Kill(entireProcessTree: true); browser.WaitForExit(5000); } catch { }
        http.Stop();
        if (!finished)
        {
            Console.WriteLine("ПРОВАЛ: прозорецът не завърши обиколката за 2 минути.");
            return 1;
        }
        var r = done.Task.Result;
        var steps = r["steps"]?.AsArray().Select(x => x?.ToString()).ToList() ?? new();
        var errors = r["errors"]?.AsArray().Select(x => x?.ToString()).ToList() ?? new();
        Console.WriteLine($"[{lang}, {look}] Обиколени: {steps.Count} ({string.Join(", ", steps)})");
        if (errors.Count == 0)
        {
            Console.WriteLine("ДОБРЕ: нито една грешка.");
            return 0;
        }
        Console.WriteLine($"ПРОВАЛ: {errors.Count} грешки:");
        foreach (var e in errors)
            Console.WriteLine("  " + e);
        return 1;
    }

    /// <summary>One request, one answer, then the connection is closed: all the browser needs here.</summary>
    private static void Talk(TcpClient client, CoreService core, string uiDir, TaskCompletionSource<JsonObject> done)
    {
        var stream = client.GetStream();
        var head = new List<byte>();
        while (head.Count < 65536)
        {
            var b = stream.ReadByte();
            if (b < 0)
                return;
            head.Add((byte)b);
            if (head.Count >= 4 && head[^1] == '\n' && head[^2] == '\r' && head[^3] == '\n' && head[^4] == '\r')
                break;
        }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2)
            return;
        var length = lines.Select(l => l.Split(':', 2)).Where(kv => kv.Length == 2 && kv[0].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(kv => int.TryParse(kv[1].Trim(), out var n) ? n : 0).FirstOrDefault();
        var body = new byte[Math.Clamp(length, 0, 10_000_000)];
        for (var read = 0; read < body.Length;)
        {
            var n = stream.Read(body, read, body.Length - read);
            if (n <= 0)
                break;
            read += n;
        }
        var (status, type, bytes) = Answer(first[0], first[1].Split('?')[0], Encoding.UTF8.GetString(body), core, uiDir, done);
        var reply = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\n" +
                    "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
        stream.Write(Encoding.ASCII.GetBytes(reply));
        stream.Write(bytes);
    }

    private static (int Status, string Type, byte[] Bytes) Answer(string method, string path, string body, CoreService core, string uiDir,
        TaskCompletionSource<JsonObject> done)
    {
        path = Uri.UnescapeDataString(path);
        if (Verbose)
            Console.Error.WriteLine("  " + method + " " + path);
        byte[] bytes;
        var type = "application/json; charset=utf-8";
        if (path == "/call")
        {
            var req = JsonNode.Parse(body)!.AsObject();
            bytes = Encoding.UTF8.GetBytes(core.Api.Reply(req["op"]!.GetValue<string>(), req["args"] as JsonObject ?? new JsonObject(), req["lang"]?.GetValue<string>() ?? "bg"));
        }
        else if (path == "/done")
        {
            done.TrySetResult(JsonNode.Parse(body)!.AsObject());
            bytes = Encoding.UTF8.GetBytes("{}");
        }
        else
        {
            var file = Path.GetFullPath(Path.Combine(uiDir, path.TrimStart('/')));
            if (!file.StartsWith(uiDir + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                return (404, "text/plain", Array.Empty<byte>());
            bytes = File.ReadAllBytes(file);
            // The window's pages may not connect anywhere; only here, to this check, they may.
            if (file.EndsWith("index.html", StringComparison.OrdinalIgnoreCase))
                bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("connect-src 'none'", "connect-src 'self'"));
            type = Path.GetExtension(file) switch
            {
                ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8",
                ".svg" => "image/svg+xml", ".png" => "image/png", _ => "application/octet-stream",
            };
        }
        return (200, type, bytes);
    }
}
