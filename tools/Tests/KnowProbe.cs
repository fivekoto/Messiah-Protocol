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
}
