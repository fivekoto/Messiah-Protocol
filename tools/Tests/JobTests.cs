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
        Waiting(check, temp, S);
    }

    // The number on top: different things that are worth a look.
    private static void Waiting(Action<string, bool> check, string temp, Func<string, string, string, string, string, Severity, Signal> ai)
    {
        using var store = new Store(Path.Combine(temp, "waiting.db"));
        var jobs = new Jobs(store);
        long Add(string kind, string title, string what, string image = @"C:\Apps\a.exe", Severity severity = Severity.Yellow) =>
            store.AddSignal(new Signal { Kind = kind, Severity = severity, Title = title, What = what, Why = "", Todo = "", Key = kind + "|" + what, Image = image }, false);
        (long, long, long, long) Now() => jobs.Waiting() is var l ? (l.Red, l.Yellow, l.Usual, l.All) : default;
        check("count: nothing waits", Now() == (0, 0, 0, 0));
        for (var i = 0; i < 31; i++)
            Add("memory", "low", "left " + i, "");
        check("count: the same again is one thing", Now() == (0, 1, 0, 31));
        Add("replaced", "a.exe", "x");
        Add("replaced", "a.exe", "x", @"C:\Other\a.exe");
        check("count: two programs with one name are two", Now() == (0, 3, 0, 33));
        long one = Add("guard", "a.exe", @"read C:\Mine\one.txt", severity: Severity.Red), two = Add("guard", "a.exe", @"read C:\Mine\two.txt", severity: Severity.Red);
        check("count: other files are another thing", Now() == (2, 3, 0, 35));
        foreach (var kind in new[] { "hidden", "hidden", "hidden" })
            store.AddSignal(ai(kind, kind + "|x", "x", "claude.exe", @"C:\Work\game", Severity.Red), false);
        check("count: of an AI tool the first time counts, the usual stands apart", Now() == (3, 3, 2, 38));
        store.AddSignal(ai("mass-change", "m|1", "40 files", "claude.exe", @"C:\Work\game", Severity.Red), false);
        var last = store.AddSignal(ai("mass-change", "m|2", "50 files", "claude.exe", @"C:\Work\game", Severity.Red), false);
        check("count: mass deletion by an AI tool always counts, once", Now() == (4, 3, 2, 40) && jobs.Waiting().Top.Count == 3 && (long)jobs.Waiting().Top[0]["id"]! == last);
        check("count: the picture marks the programs by the same", jobs.Waiting().By.Count == 4);
        jobs.Seen(last);
        check("count: opening the newest covers the earlier same ones", Now() == (3, 3, 2, 38));
        jobs.Seen(one);
        check("count: and nothing else", Now() == (2, 3, 2, 37) && store.SignalById(two)!["acked"] is 0L);
        var newer = Add("memory", "low", "left 99", "");
        jobs.Seen(newer - 1);
        var older = store.Signals(0, 0, 100, 0, true).Where(r => (string)r["kind"]! == "memory").Min(r => (long)r["id"]!) + 5;
        jobs.Seen(older);
        check("count: opening an older one leaves the newer", Now().Item2 == 3 && store.SignalById(newer)!["acked"] is 0L && store.SignalById(older - 1)!["acked"] is 1L);
        store.Ack(0);
        check("count: all seen", Now() == (0, 0, 0, 0));
    }

    public static int Look(string copy)
    {
        var store = new Store(copy, readOnly: true);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var jobs = new Jobs(store);
        var all = jobs.Waiting();
        Console.WriteLine($"red {all.Red}, yellow {all.Yellow}, usual {all.Usual}, all {all.All}: {watch.ElapsedMilliseconds} ms");
        watch.Restart();
        jobs.Waiting();
        Console.WriteLine($"asked again: {watch.Elapsed.TotalMilliseconds:0.00} ms");
        var rows = jobs.Mark(store.Signals(0, 0, 500, 1, false));
        Console.WriteLine($"{rows.Count} signals, first look {watch.ElapsedMilliseconds} ms");
        watch.Restart();
        jobs.Mark(store.Signals(0, 0, 60, 1, false));
        Console.WriteLine($"60 more: {watch.ElapsedMilliseconds} ms");
        // What waits now: of AI jobs the usual is apart from what is worth a look, and the same thing again is one.
        var waits = rows.Where(r => (long)r["acked"]! == 0).ToList();
        string Kind(Dictionary<string, object?> r) => !r.ContainsKey("job") ? "not of AI" : r["look"] == null ? "AI, usual" : "AI, worth a look";
        foreach (var g in waits.GroupBy(Kind))
        {
            Console.WriteLine($"waits, {g.Key}: {g.Count()}, different {g.Select(r => r["kind"] + "|" + r["title"]).Distinct().Count()}");
            foreach (var t in g.GroupBy(r => $"{r["severity"]} {r["kind"]} {Lang.Pick((string)r["title"]!, "bg")}").OrderByDescending(t => t.Count()))
                Console.WriteLine($"   x{t.Count()} {t.Key}  (last {((string)t.First()["ts"]!)[5..16]})");
        }
        foreach (var day in rows.GroupBy(r => ((string)r["ts"]!)[..10]))
        {
            Console.WriteLine($"{day.Key}: {day.Count()} signals, {day.Count(r => r.ContainsKey("job"))} of AI jobs, worth a look {day.Count(r => r.GetValueOrDefault("look") != null)}");
            foreach (var r in day.Where(r => r.GetValueOrDefault("look") != null))
                Console.WriteLine($"   {((string)r["ts"]!)[11..16]} {r["severity"]} {r["look"],-5} {Lang.Pick((string)r["title"]!, "bg")}   [{string.Join(" ; ", Jobs.Deeds(r).Take(5))}]");
        }
        return 0;
    }
}
