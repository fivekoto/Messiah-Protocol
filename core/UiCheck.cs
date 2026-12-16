using System.Diagnostics;
using System.Net;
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

    public static int Run(string uiDir)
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
        var temp = Path.Combine(Path.GetTempPath(), "messiah-ui-check-" + Environment.ProcessId);
        Directory.CreateDirectory(temp);
        Paths.UseTestFolder(Path.Combine(temp, "data"));
        try
        {
            var core = new CoreService(new Options(NoEtw: true));
            var output = Console.Out;
            Console.SetOut(TextWriter.Null); // the made-up signals are not news
            Seed(core);
            Console.SetOut(output);
            return Serve(core, uiDir, edge, temp);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static void Seed(CoreService core)
    {
        var facts = new Dictionary<string, string> { ["Пуснат от"] = "explorer.exe → claude.exe", ["ИИ инструмент"] = "claude.exe" };
        Signal S(string kind, Severity sev, string title, string proc, int minutesAgo) => new()
        {
            Time = DateTime.Now.AddMinutes(-minutesAgo), Kind = kind, Severity = sev, Title = title,
            What = title + ".", Why = "Проба.", Todo = "Нищо.", Key = $"{kind}|{proc}|{minutesAgo}",
            Pid = 1000 + minutesAgo, Process = proc, Image = @"C:\Test\" + proc, Facts = facts,
        };
        foreach (var s in new[]
        {
            S("leak", Severity.Red, "python.exe изнася данни", "python.exe", 3),
            S("scan", Severity.Yellow, "Някой от интернет търси пароли в сървъра ти (python.exe)", "python.exe", 50),
            S("camera", Severity.Yellow, "Claude използва микрофона", "claude.exe", 200),
            S("agent-file", Severity.Red, "Файл с инструкции за агент пуска опасна команда: CLAUDE.md", "node.exe", 1500),
            S("first-net", Severity.Gray, "curl.exe излезе в интернет за първи път", "curl.exe", 3000),
        })
            core.Bus.Raise(s);
        core.Store.AddStory(1003, @"C:\Test\python.exe", "── История: python.exe (1003) приключи ──\n   Изпрати: 1 KB");
    }

    private static int Serve(CoreService core, string uiDir, string edge, string temp)
    {
        var port = new Random().Next(20000, 40000);
        using var http = new HttpListener();
        http.Prefixes.Add($"http://localhost:{port}/");
        http.Start();
        var done = new TaskCompletionSource<JsonObject>();
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); } catch { return; }
                try { Answer(ctx, core, uiDir, done); } catch { }
            }
        });
        using var browser = Process.Start(new ProcessStartInfo(edge)
        {
            ArgumentList = { "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--enable-logging=stderr",
                             "--user-data-dir=" + Path.Combine(temp, "edge"), $"http://localhost:{port}/index.html?live&check" },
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
        Console.WriteLine($"Обиколени: {steps.Count} ({string.Join(", ", steps)})");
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

    private static void Answer(HttpListenerContext ctx, CoreService core, string uiDir, TaskCompletionSource<JsonObject> done)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        if (Verbose)
            Console.Error.WriteLine("  " + ctx.Request.HttpMethod + " " + path);
        string body = "";
        if (ctx.Request.HttpMethod == "POST")
            using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                body = reader.ReadToEnd();
        byte[] bytes;
        var type = "application/json; charset=utf-8";
        if (path == "/call")
        {
            var req = JsonNode.Parse(body)!.AsObject();
            bytes = Encoding.UTF8.GetBytes(core.Api.Reply(req["op"]!.GetValue<string>(), req["args"] as JsonObject ?? new JsonObject()));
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
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                return;
            }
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
        ctx.Response.ContentType = type;
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }
}
