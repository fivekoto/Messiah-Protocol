// Quick checks of the guard's decisions: dotnet run --project tools\Tests
// Made-up processes, files and connections go through the real code, on a throw-away folder. Nothing on this
// computer is watched, stopped or changed, and nothing goes to the network.
using System.Text;
using Messiah;
using Messiah.Core;

Console.OutputEncoding = Encoding.UTF8;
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

void Check(string what, bool ok)
{
    if (!ok) failed++;
    output.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}");
}

void With(Action<EtwMonitor, Func<string, Severity, int>> test)
{
    var store = new Store(Path.Combine(temp, Guid.NewGuid().ToString("N") + ".db"));
    var config = new Config { LearningDays = 0 };
    // Every signal counts here: the pause between equal ones is not what is being checked.
    var bus = new SignalBus(store, () => config);
    using (var etw = new EtwMonitor(bus, store, new Guard(() => config), () => config))
        test(etw, (kind, sev) => store.Signals(0, 0, 500, 0, true).Count(s => (string)s["kind"]! == kind && (long)s["severity"]! == (long)sev));
    store.Dispose();
}

int Start(EtwMonitor e, int parent, string image, string command = "x")
{
    e.Started(++pid, parent, image, command, DateTime.Now, isNew: true);
    return pid;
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

    // --- The two languages ---
    static string Here([System.Runtime.CompilerServices.CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
    Texts.Run(Check, Here());

    // --- Hidden PowerShell commands ---
    var hidden = Convert.ToBase64String(Encoding.Unicode.GetBytes("Write-Output 'hello from a hidden command'"));
    foreach (var way in new[] { "-e", "-ec", "-EC", "-en", "-enc", "-EncodedCommand", "/ec", "-enc:", "\u2013enc" })
        Check($"powershell {way} is read", Rules.HiddenCommand($"powershell.exe -NoProfile {way} {hidden}")?.StartsWith("Write-Output") == true);
    Check("in quotes too", Rules.HiddenCommand($"pwsh -ec \"{hidden}\"")?.StartsWith("Write-Output") == true);
    Check("under another name too", Rules.HiddenCommand($"renamed.exe -ec {hidden}")?.StartsWith("Write-Output") == true);
    Check("grep -e LongWord is not a hidden command", Rules.HiddenCommand("grep -e SomeVeryLongSearchWord12 file.txt") == null);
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
