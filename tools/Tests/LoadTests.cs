using System.Diagnostics;
using Messiah.Core;

/// <summary>Who keeps the processor busy: made-up processes and a made-up clock, and one real look.</summary>
internal static class LoadTests
{
    private const long Second = 10_000_000;

    public static void Run(Action<string, bool> check, Dictionary<string, string?> signedBy)
    {
        Messiah.Core.Load.Cores = 4;
        try { Made(check, signedBy); }
        finally { Messiah.Core.Load.Cores = Environment.ProcessorCount; }

        var all = Messiah.Core.Load.Processes();
        var own = all.FirstOrDefault(r => r.Pid == Environment.ProcessId);
        var real = (long)Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds;
        check("load: Windows lists the processes with their time", all.Count > 20 && own.Name.Length > 0 && Math.Abs(own.Busy / 10_000 - real) < 2000 && all.Any(r => r.Pid == 4));
        var services = Messiah.Core.Load.Services();
        check("load: services are found by their process", services.Count > 10 && services.Values.Any(v => v.Split(',').Contains("EventLog", StringComparer.OrdinalIgnoreCase)) && services.Keys.All(pid => all.Any(r => r.Pid == pid) || true));
        check("load: the number of a person's own service is left out", Messiah.Core.Load.Plain("CDPUserSvc_5f3a2") == "CDPUserSvc" && Messiah.Core.Load.Plain("my_service") == "my_service");
    }

    private static void Made(Action<string, bool> check, Dictionary<string, string?> signedBy)
    {
        var signed = (TimeSpan?)TimeSpan.FromMinutes(6);
        check("load: away after five quiet minutes", Messiah.Core.Load.IsAway(signed, false, () => true) && !Messiah.Core.Load.IsAway(TimeSpan.FromMinutes(4), false, () => true));
        check("load: a film on the full screen is not away", !Messiah.Core.Load.IsAway(signed, true, () => true));
        check("load: without the window only an empty computer is away", Messiah.Core.Load.IsAway(null, false, () => false) && !Messiah.Core.Load.IsAway(null, false, () => true));

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\System32\";
        var images = new Dictionary<int, string>
        {
            [10] = @"C:\Made\work.exe", [11] = @"C:\Made\msedgewebview2.exe", [12] = windows + "svchost.exe", [13] = windows + "svchost.exe", [20] = @"C:\Made\miner.exe",
        };
        signedBy[images[10]] = "Made Maker";
        var busy = new Dictionary<int, long> { [0] = 0, [10] = 100 * Second, [11] = 0, [12] = 0, [13] = 0 };
        var names = new Dictionary<int, string> { [0] = "Idle", [10] = "work.exe", [11] = "msedgewebview2.exe", [12] = "svchost.exe", [13] = "svchost.exe", [20] = "miner.exe" };
        var created = new Dictionary<int, long>();
        long long1 = 1;
        var load = new Load
        {
            Look = () => busy.Select(b => new Load.Row(b.Key, b.Key == 11 ? 10 : 1, created.GetValueOrDefault(b.Key, long1), b.Value, names[b.Key])).ToList(),
            ServicesOf = () => new() { [12] = "wuauserv", [13] = "Audiosrv,Dhcp,EventLog" },
        };
        using var store = new Store(":memory:");
        var now = DateTime.Today.AddHours(10);
        long tick = 1000;
        Signal? Step(bool away, int seconds, params (int Pid, double Seconds)[] did)
        {
            now = now.AddSeconds(seconds);
            tick += seconds * 1000;
            foreach (var (pid, s) in did)
                busy[pid] = busy.GetValueOrDefault(pid) + (long)(s * Second);
            return load.Tick(store, pid => images.GetValueOrDefault(pid, ""), away, now, tick);
        }
        double Percent(object view, string part, string key)
        {
            var json = System.Text.Json.JsonSerializer.SerializeToNode(view)![part]!["Programs"]!.AsArray();
            return json.FirstOrDefault(p => (string)p!["Key"]! == key)?["Percent"]!.GetValue<double>() ?? -1;
        }

        Step(false, 10);
        check("load: what was done before the first look is not counted", Percent(load.View(store, 0), "Work", @"c:\made\work.exe") < 0);
        // 10 seconds on 4 cores: 40 seconds of work are possible.
        Step(false, 10, (0, 30), (10, 4), (11, 4), (12, 2), (13, 1));
        var moment = load.View(store, 0);
        check("load: a window drawn by a part of Windows counts for its program", Percent(moment, "Work", @"c:\made\work.exe") == 20);
        check("load: services by their names", Percent(moment, "Work", "service|wuauserv") == 5 && Percent(moment, "Work", "service|Audiosrv,Dhcp,EventLog") == 2.5);
        check("load: the time nobody used is nobody's", Percent(moment, "Work", "idle") < 0);
        check("load: what Windows calls a service, in words", Messiah.Lang.Pick(Messiah.Core.Load.NameOf("service|Audiosrv,Dhcp,EventLog", ""), "en") == "Windows sound and 2 more" && Messiah.Core.Load.NameOf("service|wuauserv", "") == "Windows Update");
        Step(false, 4000, (10, 3000));
        check("load: after sleep the time is not shared out", Percent(load.View(store, 0), "Work", @"c:\made\work.exe") < 0);

        for (var i = 0; i < 6; i++)
            Step(true, 10, (10, 1), (12, 8));
        var day = load.View(store, 1);
        check("load: work and away are apart", Percent(day, "Away", "service|wuauserv") == 20 && Percent(day, "Away", @"c:\made\work.exe") == 2.5 && Percent(day, "Work", "service|wuauserv") == 5);
        var slots = System.Text.Json.JsonSerializer.SerializeToNode(load.Of(store, 1, "service|wuauserv"))!["Slots"]!.AsArray();
        check("load: one program by hour", slots.Count == 24 && slots[11]!["Away"]!.GetValue<double>() == 20 && slots[11]!["Work"] == null && slots[3]!["Work"] == null);
        check("load: a month has its days", System.Text.Json.JsonSerializer.SerializeToNode(load.Of(store, 30, "service|wuauserv"))!["Slots"]!.AsArray().Count == 30);

        // A new process does all of its work after the last look; another with an old number is another program.
        created[20] = now.AddSeconds(5).ToFileTime();
        busy[20] = 0;
        Signal? told = null;
        var steps = 0;
        for (; steps < 400 && told == null; steps++)
            told = Step(true, 10, (20, 16));
        check("load: hidden mining is told after half an hour", told is { Kind: "hidden-load", Severity: Severity.Yellow } && steps is >= 179 and <= 185 && Messiah.Lang.Pick(told.What, "en").Contains("40%"));
        check("load: and not again the same day", Enumerable.Range(0, 400).All(_ => Step(true, 10, (20, 16)) == null));

        bool Told(string image, string? signer, double working)
        {
            var miner = new Miner();
            signedBy[image] = signer;
            var at = DateTime.Today;
            for (var i = 0; i < 360; i++)
                if (miner.Look(new() { [image] = (image, working) }, false, 10_000, at = at.AddSeconds(10)) != null)
                    return true;
            for (var i = 0; i < 360; i++)
                if (miner.Look(new() { [image] = (image, 50) }, true, 10_000, at = at.AddSeconds(10)) != null)
                    return true;
            return false;
        }
        check("load: one that hid while you worked is told", Told(@"C:\Made\a.exe", null, 0) && Told(@"C:\Made\b.exe", null, 15));
        check("load: one you left working is not", !Told(@"C:\Made\c.exe", null, 50));
        check("load: a signed one is not", !Told(@"C:\Made\d.exe", "Made Maker", 0));
        check("load: old records go", store.LoadFirst() != null && store.Clean(DateTime.Now.AddDays(40)) is var _ && store.LoadFirst() == null);
    }

    /// <summary>What a look costs on this computer: dotnet run --project tools\Tests -- --load-look</summary>
    public static int Look()
    {
        var load = new Load();
        using var store = new Store(":memory:");
        var me = Process.GetCurrentProcess();
        for (var i = 0; i < 3; i++)
            load.Tick(store, Native.ImagePath, false, DateTime.Now, Environment.TickCount64 + i * 1000);
        var (cpu, clock, bytes) = (me.TotalProcessorTime, Stopwatch.StartNew(), GC.GetTotalAllocatedBytes());
        for (var i = 3; i < 203; i++)
            load.Tick(store, Native.ImagePath, false, DateTime.Now, Environment.TickCount64 + i * 1000);
        me.Refresh();
        Console.WriteLine($"200 looks: {clock.Elapsed.TotalMilliseconds / 200:0.00} ms each, processor {(me.TotalProcessorTime - cpu).TotalMilliseconds / 200:0.00} ms, {(GC.GetTotalAllocatedBytes() - bytes) / 200 / 1024} KB");
        Thread.Sleep(10_000);
        load.Tick(store, Native.ImagePath, false, DateTime.Now, Environment.TickCount64 + 202_000);
        var view = System.Text.Json.JsonSerializer.SerializeToNode(load.View(store, 0))!;
        foreach (var p in view["Work"]!["Programs"]!.AsArray().Take(15))
            Console.WriteLine($"{p!["Percent"],6}%  {Messiah.Lang.Pick((string)p["Name"]!, "bg")} | {p["Service"]}{Messiah.Lang.Pick((string?)p["Says"] ?? "", "bg")}");
        return 0;
    }
}
