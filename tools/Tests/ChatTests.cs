using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Messiah;

/// <summary>The conversation, against a made-up model on this computer that answers what each test tells it to.</summary>
internal static class ChatTests
{
    private sealed class Model : IDisposable
    {
        private readonly HttpListener web = new();
        public readonly int Port;
        public readonly List<JsonObject> Asked = new();
        public Queue<(int Status, string Body)> Answers = new();
        public int WaitMs;

        public Model()
        {
            var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            free.Start();
            Port = ((IPEndPoint)free.LocalEndpoint).Port;
            free.Stop();
            web.Prefixes.Add($"http://127.0.0.1:{Port}/");
            web.Start();
            _ = Task.Run(async () =>
            {
                while (web.IsListening)
                    try
                    {
                        var c = await web.GetContextAsync();
                        var (status, body) = (200, """{"object":"list","data":[{"id":"koboldcpp/Example-14B"},{"id":"far:cloud"},{"id":"text-embed-1"}]}""");
                        if (c.Request.HttpMethod == "POST")
                        {
                            using var read = new StreamReader(c.Request.InputStream, Encoding.UTF8);
                            var asked = JsonNode.Parse(await read.ReadToEndAsync())!.AsObject();
                            lock (Asked)
                                Asked.Add(asked);
                            await Task.Delay(WaitMs);
                            (status, body) = Answers.Count > 0 ? Answers.Dequeue() : (200, Says("the end"));
                        }
                        c.Response.StatusCode = status;
                        await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body));
                        c.Response.Close();
                    }
                    catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException) { }
            });
        }

        public string Url => $"http://127.0.0.1:{Port}/v1/chat/completions";
        public void Dispose() => web.Close();
    }

    private static string Says(string text, params (string Name, string Args)[] calls)
    {
        var said = new JsonObject { ["role"] = "assistant", ["content"] = text };
        if (calls.Length > 0)
            said["tool_calls"] = new JsonArray(calls.Select((c, i) => (JsonNode)new JsonObject { ["id"] = "c" + i, ["type"] = "function", ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Args } }).ToArray());
        return new JsonObject { ["model"] = "models/Example-14B.gguf", ["choices"] = new JsonArray(new JsonObject { ["message"] = said }) }.ToJsonString();
    }

    public static async Task Run(Action<string, bool> check)
    {
        using var model = new Model();
        var guard = new List<string>();
        var steps = new List<string>();
        Chat New() => new((op, args) =>
        {
            guard.Add(op + " " + args.ToJsonString());
            return op == "know.period" && args["from"]!.ToString() == "soon" ? throw new InvalidOperationException("a wrong time")
                : Task.FromResult<JsonNode?>(new JsonObject { ["op"] = op, ["sent"] = 2_500_000, ["empty"] = "", ["command"] = "run --password=abcd1234" });
        }, about => Task.FromResult(new JsonObject { ["about"] = about.DeepClone() }));
        void Will(params string[] bodies) { model.Asked.Clear(); guard.Clear(); steps.Clear(); model.Answers = new(bodies.Select(b => (200, b))); }
        Task<Chat.Reply> Ask(Chat c, string q, JsonObject? about = null) => c.Ask(model.Url, "", q, about, "en", steps.Add);
        static string All(JsonObject request) => string.Join("\n", request["messages"]!.AsArray().Select(m => m!["content"]!.ToString()));
        async Task<string> Fails(Func<Task> what) { try { await what(); return ""; } catch (InvalidOperationException ex) { return ex.Message; } }

        // The model looks further by itself, then answers.
        var chat = New();
        Will(Says("", ("traffic", """{"program":"tool.exe","days":3}"""), ("what_happened", """{"from":"soon"}""")), Says("<think>hm</think>\nIt is tool.exe."));
        var reply = await Ask(chat, "Who sent the most this week?");
        check("chat: the answer, without the thinking, signed by the model", reply.Text == "It is tool.exe." && reply.Model == "Example-14B");
        check("chat: first the facts for the question, for the period in it, then what the model asks for", guard.Count == 3 && guard[0].StartsWith("know.ask") && guard[0].Contains("168") && guard[1] == """know.traffic {"days":3,"program":"tool.exe"}""");
        check("chat: what it read is told and kept", steps.Count == 2 && steps[1] == "Looked at the traffic of tool.exe" && reply.Steps.Count == 2 && reply.Steps[1].Facts.Contains("2.5 MB"));
        check("chat: sizes are readable, empty parts and keys do not go out", All(model.Asked[1]) is var sent && sent.Contains("2.5 MB") && !sent.Contains("\"empty\"") && !sent.Contains("abcd1234"));
        check("chat: a wrong question of the model is answered with the reason", sent.Contains("a wrong time"));

        Will(Says("Yes."));
        await Ask(chat, "And before that?");
        check("chat: it remembers the question and the answer", All(model.Asked[0]) is var later && later.Contains("Who sent the most") && later.Contains("It is tool.exe.") && !later.Contains("a wrong time"));
        Will(Says("A."), Says("B."));
        await Ask(chat, "", new JsonObject { ["signal"] = 7 });
        await Ask(chat, "Is it normal?");
        check("chat: the next question keeps the signal at hand, and looks up its own facts too", guard.Count == 1 && guard[0].StartsWith("know.ask") && All(model.Asked[1]).Contains("\"signal\":7") && All(model.Asked[0]).Contains("Explain this to me."));
        chat.Forget();
        Will(Says("C."));
        await Ask(chat, "New");
        check("chat: a new conversation knows nothing of the old one", !All(model.Asked[0]).Contains("tool.exe") && !All(model.Asked[0]).Contains("\"signal\":7"));

        // Smaller models write their questions as text.
        chat = New();
        Will(Says("<tool_call>{\"name\":\"ai_tools\",\"arguments\":{\"days\":2}}</tool_call>"), Says("Done."));
        check("chat: a question to the guard written as text", (await Ask(chat, "x")).Text == "Done." && guard[1].StartsWith("aiTools"));
        check("chat: an answer that is only an example is not a question", Chat.Calls(null, "{\"name\":\"rm\",\"arguments\":{}}").Count == 0 && Chat.Calls(null, "Use overview.").Count == 0);

        // Only what is on the list, and not without end.
        chat = New();
        Will(Says("", ("stop_program", """{"id":1}"""), ("overview", "not json")), Says("No."));
        await Ask(chat, "x");
        check("chat: something not on the list is refused, the rest goes on", All(model.Asked[1]).Contains("There is no such tool") && guard.Count == 2 && guard[1].StartsWith("know.overview"));
        check("chat: nothing on the list changes anything", model.Asked[0]["tools"]!.AsArray().Select(x => x!["function"]!["name"]!.ToString()).SequenceEqual(new[] { "overview", "what_happened", "explain_signal", "find", "traffic", "ai_tools", "guarded_folders", "starts_with_windows" }));
        chat = New();
        Will(Enumerable.Repeat(Says("", ("overview", """{"hours":5}""")), 6).Append(Says("Enough.")).ToArray());
        reply = await Ask(chat, "x");
        check("chat: a model that only asks is told to answer, and nothing is read twice", reply.Text == "Enough." && guard.Count == 2 && model.Asked.Count == 7 && model.Asked[6]["tools"] == null);

        // Programs that do not know tools.
        chat = New();
        Will(); model.Answers = new([(400, "no tools here"), (200, Says("Simple."))]);
        check("chat: a model that cannot ask further still answers", (await Ask(chat, "x")).Text == "Simple." && model.Asked[1]["tools"] == null);
        Will(); model.Answers = new([(500, "a"), (500, "broken")]);
        check("chat: an error is told", (await Fails(() => Ask(chat, "x"))).Contains("500"));
        Will("<html>", "<html>");
        check("chat: something that is not a model is told", (await Fails(() => Ask(chat, "x"))).Contains("not a model"));
        Will(Says(""));
        check("chat: an empty answer is told", (await Fails(() => Ask(chat, "x"))).Length > 0);

        model.WaitMs = 3000;
        Will(Says("late"));
        var slow = Fails(() => Ask(chat, "x"));
        await Task.Delay(300);
        chat.Stop();
        check("chat: the answer can be stopped", await Task.WhenAny(slow, Task.Delay(1500)) == slow && await slow == "Stopped.");
        model.WaitMs = 0;

        // The facts about one signal: what matters first, the neighbours apart.
        static JsonObject Pack(string what, int often = 1) => new() { ["messiahSignal"] = new JsonObject { ["title"] = "a.exe sends data", ["severity"] = 2, ["what"] = what },
            ["around"] = new JsonObject { ["sameKindFromThisProgramIn30Days"] = often, ["tenMinutesAround"] = new JsonObject { ["signals"] = new JsonArray(new JsonObject { ["title"] = "another thing" }) } } };
        string Notice(JsonObject pack) => Chat.OfSignal(pack, "en")["noticeFirst"]?.ToString() ?? "";
        const string work = "x\n\n• r.exe – files opened: 2, sent nothing afterwards\n• s.exe – sent 83 KB, opened none of these files\n\nCareful, among them: a file with keys (.env).\n\nFiles:\n• <profile>\\AppData\\Local\\Temp\\t\\.env – 1 KB, no longer there";
        check("signal facts: who opened did not send, and the files were working files", Notice(Pack(work)) is var calm && calm.Contains("r.exe") && calm.Contains("s.exe") && calm.Contains("Temp") && calm.Contains("already deleted") && !calm.Contains("at least"));
        check("signal facts: cookies are never calm, however often", Notice(Pack("x\n\nCareful, among them: cookies.\n\nFiles:\n• C:\\u\\cookies.sqlite – 97 KB", 110)) is var wary && wary.Contains("at least") && wary.Contains("110") && !wary.Contains("Temp"));
        check("signal facts: one that both opened and sent is not excused", Notice(Pack("x\n\n• r.exe – files opened: 2, sent 90 KB\n\nFiles:\n• C:\\u\\a.docx – 50 KB")) == "");
        check("signal facts: the neighbours are apart", Chat.OfSignal(Pack(work), "en") is var ordered && ordered["around"] == null && ordered["OTHER_events_in_these_minutes_NOT_part_of_this_signal"]!.AsArray().Count == 1);

        var found = await Chat.Find([(model.Port, "Example")]);
        check("a model on this computer is found; one on the internet or not for talking is not offered", found.Count == 1 && found[0] == new Chat.Found($"http://127.0.0.1:{model.Port}/v1", "Example", "koboldcpp/Example-14B"));
        var noon = new DateTime(2027, 1, 10, 12, 0, 0);
        bool Is(string q, string? from, string? to) => Chat.PeriodIn(q, noon) is var p && (from == null ? p == null : p == (DateTime.Parse(from), DateTime.Parse(to!)));
        check("exact hours in a question", Is("Какво стана вчера вечерта между 20 и 22 часа?", "2027-01-09 20:00", "2027-01-09 22:00") && Is("от 9:30 до 11:00", "2027-01-10 09:30", "2027-01-10 11:00")
            && Is("between 22 and 2 yesterday", "2027-01-09 22:00", "2027-01-10 02:00") && Is("между 20 и 22 часа", "2027-01-09 20:00", "2027-01-09 22:00"));
        check("a named day in a question", Is("Какво стана вчера?", "2027-01-09", "2027-01-10") && Is("снощи", "2027-01-09 18:00", "2027-01-10 06:00"));
        check("no exact period where none is named", Is("Какво стана днес?", null, null) && Is("файлове между 5 и 10 MB", null, null) && Is("от 99 до 120 часа", null, null));
        check("received is not called intercepted", Chat.Received("Brave е прехванал 7 GB, прехвана") == "Brave е получил 7 GB, прехвана");
        check("the period in a question", Chat.HoursIn("Какво стана вчера?") == 72 && Chat.HoursIn("през тази седмица") == 168 && Chat.HoursIn("last month") == 720 && Chat.HoursIn("Кой изпрати най-много?") == 24);
    }
}
