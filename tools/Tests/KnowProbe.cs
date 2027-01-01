using System.Text.Json;
using Messiah.Core;

/// <summary>--know copy.db [program]: what an AI would get, from a COPY of a real database: how long each answer is and how fast.</summary>
internal static class KnowProbe
{
    public static int Run(string db, string program)
    {
        using var store = new Store(db);
        var o = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        Messiah.Lang.AddTo(o, "bg");
        void Say(string name, Func<object?> ask)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var text = JsonSerializer.Serialize(ask(), o);
            Console.WriteLine($"== {name}: {text.Length} characters, {watch.ElapsedMilliseconds} ms\n{text[..Math.Min(text.Length, 1500)]}\n");
        }
        Say("overview", () => Know.Overview(store, new Config(), 24));
        Say("period", () => Know.Period(store, DateTime.Now.AddHours(-1), DateTime.Now));
        Say("ask", () => Know.Ask(store, new Config(), "Какво прави " + program + " и кой изпрати най-много?", 168));
        Say("find", () => Know.Find(store, program));
        Say("traffic", () => Know.Traffic(store, program, 7));
        Say("traffic of all", () => Know.Traffic(store, null, 7));
        Say("folders", () => Know.Folders(store, new Config(), 7));
        Say("around the last red", () => store.Signals(0, 0, 1, 2, false).FirstOrDefault() is { } s ? Know.Around(store, s) : null);
        return 0;
    }

    /// <summary>--know copy.db address model --ask question|signal:number …: a real model on this computer, over a COPY of a real database.</summary>
    public static int Ask(string db, string url, string model, string[] questions)
    {
        using var store = new Store(db);
        var o = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DictionaryKeyPolicy = null };
        Messiah.Lang.AddTo(o, "bg");
        System.Text.Json.Nodes.JsonNode? Json(object? x) => System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(x, o));
        var chat = new Messiah.Chat((op, a) => Task.FromResult(op switch
        {
            "know.ask" => Json(Know.Ask(store, new Config(), a["q"]!.ToString(), (int)a["hours"]!)),
            "know.overview" => Json(Know.Overview(store, new Config(), (int)a["hours"]!)),
            "know.period" => Json(Know.Period(store, Know.Moment(a["from"]!.ToString()), a["to"] is { } to ? Know.Moment(to.ToString()) : DateTime.Now)),
            "know.find" => Json(Know.Find(store, a["q"]!.ToString())),
            "know.traffic" => Json(Know.Traffic(store, a["program"]?.ToString(), (int)a["days"]!)),
            "know.folders" => Json(Know.Folders(store, new Config(), (int)a["days"]!)),
            _ => throw new InvalidOperationException("not in this probe"),
        }), about =>
        {
            var s = store.SignalById(long.Parse(about["signal"]!.ToString())) ?? throw new InvalidOperationException("no such signal");
            var pack = new System.Text.Json.Nodes.JsonObject { ["messiahSignal"] = Json(s), ["around"] = Json(Know.Around(store, s)), ["rule"] = Json(Catalog.Find((string)s["kind"]!) is { } r ? new { r.Name, r.Meaning } : null) };
            pack["messiahSignal"]!["facts"] = null;
            return Task.FromResult(pack);
        });
        foreach (var q in questions)
        {
            var id = q.StartsWith("signal:") ? q[7..] : null;
            if (id != null)
                chat.Forget();
            try
            {
                var r = chat.Ask(url.TrimEnd('/') + "/chat/completions", model, id != null ? "" : q, id != null ? new() { ["signal"] = long.Parse(id) } : null, "bg", _ => { }).GetAwaiter().GetResult();
                Console.WriteLine($"=== {q}  [{r.Model}, {r.Seconds} s, {string.Join(" / ", r.Steps.Select(x => x.What + " " + x.Facts.Length))}]\n{r.Text}\n");
            }
            catch (InvalidOperationException ex) { Console.WriteLine($"=== {q}\nERROR {ex.Message}\n"); }
        }
        return 0;
    }
}
