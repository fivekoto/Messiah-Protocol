using System.Diagnostics;
using System.Security.Principal;
using Messiah.Core;

/// <summary>
/// As administrator, on its own dummy folder: an ordinary program reads a guarded folder (the bait must stop it before
/// the other files), then tries a locked one, and the lock is taken off the two ways that do not need Messiah's settings.
/// </summary>
internal static class LockProbe
{
    public static int Run(string temp)
    {
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Console.WriteLine("Run this from PowerShell opened as administrator.");
            return 2;
        }
        var failed = 0;
        void Check(string what, bool ok) { if (!ok) failed++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}"); }
        var box = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC")!, "messiah-lock-" + Guid.NewGuid().ToString("N")[..8]);
        var answers = Path.Combine(temp, "answers");
        Directory.CreateDirectory(box);
        Directory.CreateDirectory(answers);
        try
        {
            foreach (var n in new[] { "a.txt", "contract.txt", "z.txt" }) File.WriteAllText(Path.Combine(box, n), "DUMMY-CONTENTS");
            // Without administrator rights, as any program you start. What it could read goes to a file.
            string Reader(string name)
            {
                var script = Path.Combine(answers, name + ".cmd");
                var heard = Path.Combine(answers, name + ".txt");
                File.WriteAllText(script, $"@echo start> \"{heard}\"\r\n@for /f \"delims=\" %%f in ('dir /b /a-d \"{box}\"') do @type \"{box}\\%%f\" >> \"{heard}\" 2>&1\r\n@type \"{box}\\contract.txt\" >> \"{heard}\" 2>&1\r\n@icacls \"{box}\" /reset >> \"{heard}\" 2>&1\r\n@echo end>> \"{heard}\"\r\n");
                using var p = Process.Start(new ProcessStartInfo("runas.exe", $"/trustlevel:0x20000 \"cmd.exe /c {script}\"") { UseShellExecute = false, CreateNoWindow = true })!;
                p.WaitForExit();
                Thread.Sleep(8000);
                return File.Exists(heard) ? File.ReadAllText(heard) : "";
            }
            var config = new Config { LearningDays = 0, Guards = { new GuardFolder { Path = box } } };
            var store = new Store(Path.Combine(temp, "lock.db"));
            var guard = new Guard(() => config);
            using var etw = new EtwMonitor(new SignalBus(store, () => config), store, guard, () => config) { Session = "Messiah-Lock-Check" };
            new Thread(() => { try { etw.Run(); } catch (Exception e) { Console.WriteLine(e.Message); } }) { IsBackground = true }.Start();
            guard.PlantBait();
            guard.HoldBait();
            Thread.Sleep(4000);
            // A new file is looked at by the antivirus first: wait until the bait is held again.
            var bait = Path.Combine(box, Guard.BaitNames[0]);
            for (var i = 0; i < 100 && !guard.Baits.Holds(bait); i++) Thread.Sleep(100);
            Check("bait: held", guard.Baits.Holds(bait));

            var one = Reader("guarded");
            Check("bait: the program started", one.Contains("start"));
            Check("bait: it was stopped before it read any file", !one.Contains("DUMMY-CONTENTS") && !one.Contains("end"));

            config.Guards[0].Locked = true;
            var problems = FolderLock.Sync(() => config, c => c(config), _ => { });
            var two = Reader("locked");
            Check("lock: the program ran to its end", problems.Count == 0 && two.Contains("end"));
            Check("lock: it could not read anything", !two.Contains("DUMMY-CONTENTS"));
            Check("lock: nor take the lock off", FolderLock.IsClosed(box));
            Check("lock: the attempt is told", store.Signals(0, 0, 100, 0, true).Any(s => ((string)s["key"]!).EndsWith("|refused")));
            using (var p = Process.Start(new ProcessStartInfo("icacls.exe", $"\"{box}\" /reset /T /Q") { UseShellExecute = false, CreateNoWindow = true })!)
                p.WaitForExit();
            guard.Baits.Dispose();
            etw.Stop(); // or the alarm would stop the last reader
            Thread.Sleep(2000);
            Check("way out without Messiah: Windows' own command as administrator", !FolderLock.IsClosed(box) && Reader("after").Contains("DUMMY-CONTENTS"));
        }
        finally
        {
            if (Directory.Exists(box) && FolderLock.IsClosed(box))
                FolderLock.Open(box, null);
            try { Directory.Delete(box, true); Console.WriteLine("The dummy folder is removed."); }
            catch (Exception e) { Console.WriteLine($"Left behind: {box} ({e.Message})"); }
        }
        Console.WriteLine(failed == 0 ? "\nLock check passed." : $"\nFAILED: {failed}");
        return failed == 0 ? 0 : 1;
    }
}
