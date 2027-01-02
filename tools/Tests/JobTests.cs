using System.Text.Json;
using Messiah;
using Messiah.Core;

/// <summary>Which signals belong to one AI job, and which of them are worth a look.</summary>
internal static class JobTests
{
    public static void Run(Action<string, bool> check, string temp)
    {
        var store = new Store(Path.Combine(temp, "jobs.db"));
        Signal S(string kind, string key, string what = "x", string ai = "claude.exe", string project = @"C:\Work\game", Severity severity = Severity.Red) => new()
        {
            Kind = kind, Severity = severity, Title = kind, What = what, Why = "", Todo = "", Key = key,
            Facts = new() { ["ИИ инструмент"] = ai, ["работи в"] = project },
        };
        string? Look(Signal s)
        {
            var id = store.AddSignal(s, false);
            return new Jobs(store).Mark(store.Signals(0, 0, 50, 0, true)).Single(r => (long)r["id"]! == id).GetValueOrDefault("look") as string;
        }
        string Leak(string file, string to) => $"…\n\nИзпратено най-много към:\n• {to} – 9 KB\n\nКой го е пуснал: a.exe";
        const string temporary = @"C:\Users\Ivan\AppData\Local\Temp\run-";
        const string key = @"leak|c:\apps\claude.exe|Red|now|";
        check("job: the first time is worth a look", Look(S("leak", key + temporary + @"1\.env", Leak("", "api.example.com (192.0.2.1:443)"))) == "first");
        check("job: the same again is not, whatever the temporary folder is called", Look(S("leak", key + temporary + @"22\.env", Leak("", "eu.example.com (192.0.2.7:443)"))) == null);
        check("job: the same files to a new place are", Look(S("leak", key + temporary + @"3\.env", Leak("", "drop.example.net (192.0.2.1:443)"))) == "first");
        check("job: also to a bare address", Look(S("leak", key + temporary + @"3\.env", Leak("", "203.0.113.9:8080"))) == "first");
        check("job: a file outside the temporary folders is", Look(S("leak", key + @"C:\Users\Ivan\Documents\Contracts", Leak("", "api.example.com (192.0.2.1:443)"))) == "first");
        check("job: what one tool does is not routine for another", Look(S("leak", key + temporary + @"1\.env", Leak("", "api.example.com (192.0.2.1:443)"), "codex.exe")) == "first");
        check("job: a key of a new kind is", Look(S("secret", @"secret|c:\a.exe|файл с ключове (.env)", @"отвори C:\Work\.env.")) == "first" && Look(S("secret", @"secret|c:\b.exe|файл с ключове (.env)", @"отвори C:\Work\.env.")) == null &&
            Look(S("secret", @"secret|c:\b.exe|ключ за SSH", @"отвори C:\Users\Ivan\.ssh\id_rsa.")) == "first");
        check("job: serious kinds always are", new[] { "mass-change", "guard", "command", "known-bad-file", "something-new" }.All(k => Look(S(k, k)) == "kind" && Look(S(k, k)) == "kind"));
        check("job: a grey one never is", Look(S("ai-script", "ai-script|x", severity: Severity.Gray)) == null);
        store.AddSignal(S("hidden", "hidden|x", project: @"C:\Work\site"), false);
        store.AddSignal(S("hidden", "hidden|x", ai: "", project: ""), false);
        var rows = new Jobs(store).Mark(store.Signals(0, 0, 50, 0, true));
        string Job(Dictionary<string, object?> r) => JsonSerializer.Serialize(r.GetValueOrDefault("job"));
        check("job: each project is its own, and without an AI tool there is none", Job(rows[0]) == "null" && Job(rows[1]).Contains("\"Claude\"") && Job(rows[1]).Contains("\"site\"") && Job(rows[2]).Contains("\"game\""));
        check("job: nothing is left out and no colour changes", rows.Count == 22 && rows.Count(r => (long)r["severity"]! == 2) == 21);
        store.AckAll(new[] { (long)rows[1]["id"]!, (long)rows[2]["id"]! });
        check("job: opening one marks only its own as seen", store.Signals(0, 0, 50, 0, true).Count(r => (long)r["acked"]! == 1) == 2);
        store.Dispose();
    }

    public static int Look(string copy)
    {
        var store = new Store(copy, readOnly: true);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var jobs = new Jobs(store);
        var rows = jobs.Mark(store.Signals(0, 0, 500, 1, false));
        Console.WriteLine($"{rows.Count} signals, first look {watch.ElapsedMilliseconds} ms");
        watch.Restart();
        jobs.Mark(store.Signals(0, 0, 60, 1, false));
        Console.WriteLine($"60 more: {watch.ElapsedMilliseconds} ms");
        foreach (var day in rows.GroupBy(r => ((string)r["ts"]!)[..10]))
        {
            Console.WriteLine($"{day.Key}: {day.Count()} signals, {day.Count(r => r.ContainsKey("job"))} of AI jobs, worth a look {day.Count(r => r.GetValueOrDefault("look") != null)}");
            foreach (var r in day.Where(r => r.GetValueOrDefault("look") != null))
                Console.WriteLine($"   {((string)r["ts"]!)[11..16]} {r["severity"]} {r["look"],-5} {Lang.Pick((string)r["title"]!, "bg")}   [{string.Join(" ; ", Jobs.Deeds(r).Take(5))}]");
        }
        return 0;
    }
}
