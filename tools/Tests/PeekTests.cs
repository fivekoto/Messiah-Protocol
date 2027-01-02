using System.Text.Json;
using System.Text.Json.Nodes;
using Messiah;
using Messiah.Core;

/// <summary>Who follows the keyboard, reads what was copied or films the screen, with made-up events.</summary>
internal static class PeekTests
{
    public static void Run(Action<string, bool> check, Func<EtwMonitor, int, string, string, int> start, string temp, Dictionary<string, string?> signedBy)
    {
        const string known = @"C:\Program Files\Chat\chat.exe", unknown = @"C:\Apps\odd.exe", python = @"C:\Program Files\Python\python.exe";
        signedBy[known] = "Example Ltd";
        signedBy[python] = "Example Foundation";
        var config = new Config { LearningDays = 30 }; // also while learning
        using var store = new Store(Path.Combine(temp, "peeks.db"));
        store.SetState("installedAt", DateTime.Now.ToString("O"));
        var bus = new SignalBus(store, () => config);
        using var e = new EtwMonitor(bus, store, new Guard(() => config), () => config);
        var peeks = new Peeks(store, bus, e, () => config);
        var clock = DateTime.Now;

        void Hear(int id, int from, params (string Name, object Value)[] values) =>
            peeks.Heard(id, from, name => values.FirstOrDefault(v => v.Name == name).Value, clock);
        void Keyboard(int pid, uint flags, ushort usage = 6) => Hear(1001, pid, ("UsagePage", (ushort)1), ("Usage", usage), ("Flags", flags), ("ProcessId", (uint)pid));
        var number = 0u;
        void CopyThenRead(int reader, double seconds, int owner = 77)
        {
            number++;
            clock = clock.AddMinutes(1);
            Hear(460, owner, ("Pid", (uint)owner));
            clock = clock.AddSeconds(seconds);
            for (var forms = 0; forms < 3; forms++)
                Hear(463, 0, ("CallerPid", (uint)reader), ("OwnerPid", (uint)owner), ("ClipboardSequenceNumber", number));
        }
        List<Dictionary<string, object?>> Signals()
        {
            peeks.Save(now: true);
            return store.Signals(0, 0, 100, 0, true).Where(s => (string)s["kind"]! == "peek").ToList();
        }
        int Count(Severity s) => Signals().Count(x => (long)x["severity"]! == (long)s && (long)x["learned"]! == 0);
        long Times(string image, string what) => store.Asks(DateTime.Today, DateTime.Today).Where(r => r.Image == image && r.What == what).Sum(r => r.Times);

        int chat = start(e, 0, known, "x"), odd = start(e, 0, unknown, "x");

        // What counts.
        Keyboard(chat, 0);        // only in its own window
        Keyboard(chat, 0x100, 2); // the mouse
        Keyboard(chat, 1);        // stopped
        Hear(1002, chat, ("FilterType", 2u), ("pstrLib", ""));
        Hear(1002, chat, ("FilterType", 3u), ("pstrLib", "x.dll"));
        check("peek: its own window, the mouse and other hooks are not following the keyboard", Signals().Count == 0 && Times(known, "keys") == 0);
        Keyboard(chat, 0x100);
        Hear(1002, chat, ("FilterType", 13u), ("pstrLib", ""));
        Hear(1002, chat, ("FilterType", 2u), ("pstrLib", "x.dll"));
        Hear(1003, 0, ("PID", (uint)chat), ("BackgroundCallCount", 90u));
        CopyThenRead(chat, 0.1);
        CopyThenRead(chat, 30);
        CopyThenRead(chat, 0.1, owner: chat);
        peeks.Filmed("Example.Store_abc");
        check("peek: a known program is only counted, one copied thing once", Signals().Count == 0 && Times(known, "keys") == 4 && Times(known, "copied") == 2 && Times("Example.Store_abc", "screen") == 1);

        // An unknown one.
        Keyboard(odd, 0x100);
        check("peek: an unknown program that follows the keyboard is yellow, also while learning", Count(Severity.Yellow) == 1 && Count(Severity.Red) == 0);
        e.OnSend(odd, "192.168.77.5", 80, 50_000);
        e.OnSend(odd, "203.0.113.9", 443, 600);
        check("peek: sending at home, or only a greeting, is not red", Count(Severity.Red) == 0);
        e.OnSend(odd, "203.0.113.9", 443, 900);
        check("peek: it sends to the internet: red", Count(Severity.Red) == 1);
        e.OnSend(odd, "203.0.113.9", 443, 90_000);
        check("peek: told once", Count(Severity.Red) == 1 && Count(Severity.Yellow) == 1);
        var red = Signals().First(s => (long)s["severity"]! == 2);
        check("peek: the red one says how much and where, in both languages", Lang.Pick((string)red["what"]!, "bg").Contains("203.0.113.9") && Lang.Pick((string)red["title"]!, "en") == "odd.exe follows the keyboard and sends data out");

        // What was copied: by hand or at once.
        var slow = start(e, 0, @"C:\Apps\editor.exe", "x");
        for (var i = 0; i < 5; i++) CopyThenRead(slow, 3);
        check("peek: pasting by hand into an unknown program is no signal", Count(Severity.Yellow) == 1);
        var quick = start(e, 0, @"C:\Apps\grabber.exe", "x");
        CopyThenRead(quick, 0.05);
        CopyThenRead(quick, 0.05);
        check("peek: twice at once may be chance", Count(Severity.Yellow) == 1);
        CopyThenRead(quick, 0.05);
        check("peek: everything at once is a signal", Count(Severity.Yellow) == 2);

        // The screen, by the path of the program.
        start(e, 0, @"C:\Apps\film.exe", "x");
        peeks.Filmed(@"C:\Apps\film.exe");
        check("peek: an unknown program films the screen", Count(Severity.Yellow) == 3);

        // Scripts: the signature is of Python, not of the script.
        int typed = start(e, 0, python, "python.exe"), script = start(e, 0, python, @"python.exe C:\Apps\keys.py");
        Keyboard(typed, 0x100);
        check("peek: Python with nothing to run is known", Count(Severity.Yellow) == 3);
        Keyboard(script, 0x100);
        check("peek: a script is not", Count(Severity.Yellow) == 4);

        // "This is normal" on the yellow one covers the red one.
        var key = (string)Signals().First(s => ((string)s["key"]!).Contains("keys.py"))["key"]!;
        store.MarkNormal(key, "user");
        e.OnSend(script, "203.0.113.9", 443, 90_000);
        check("peek: normal stays normal when it sends", Count(Severity.Red) == 1);

        // It had sent before, and it ends right after it sends.
        var late = start(e, 0, @"C:\Apps\late.exe", "x");
        e.OnSend(late, "203.0.113.9", 443, 90_000);
        Keyboard(late, 0x100);
        check("peek: what it sent before does not count", Count(Severity.Yellow) == 5 && Count(Severity.Red) == 1);
        e.OnSend(late, "203.0.113.9", 443, 5_000);
        e.Stopped(late, DateTime.Now);
        check("peek: what it sent just before its end does", Count(Severity.Red) == 2);

        config.RulesOff.Add("peek");
        var off = start(e, 0, @"C:\Apps\off.exe", "x");
        Keyboard(off, 0x100);
        check("peek: switched off it still counts, quietly", Count(Severity.Yellow) == 5 && Times(@"C:\Apps\off.exe", "keys") == 1);

        // The two lists do not mix.
        store.AddAsks(DateTime.Today, new[] { (@"c:\apps\odd.exe", unknown, "disk", 3L) });
        string[] Whats(object list) => JsonSerializer.SerializeToNode(list)!.AsArray().SelectMany(p => p!["Items"]!.AsArray()).Select(i => (string)i!["What"]!).Distinct().Order().ToArray();
        check("peek: its list and the one of the computer's numbers do not mix", Whats(peeks.View(Array.Empty<string>())).SequenceEqual(new[] { "copied", "keys", "screen" }) &&
            Whats(new Asks().View(store, e.ImageOf, Array.Empty<string>())).SequenceEqual(new[] { "disk" }));
        check("peek: for one program only its own", JsonSerializer.SerializeToNode(peeks.View(new[] { @"c:\apps\odd.exe" }))!.AsArray().Count == 1);
    }
}
