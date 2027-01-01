using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;

namespace Messiah.Core;

/// <summary>
/// Installing and removing Messiah. The installer is this same program (Messiah.Core.exe) with a signed release
/// added at its end: Messiah-Setup.exe = the guard + the release zip + manifest.json + manifest.sig + a footer.
/// It checks the signature with the same key as the updates, unpacks the files (every hash checked), puts them in
/// Program Files, registers the service, the window at sign-in, a Start menu entry and an entry in Installed apps.
/// Removing: from Installed apps (Messiah.Core.exe uninstall), asks whether to delete Messiah's data too.
/// </summary>
internal static class Setup
{
    public const string ServiceName = "Messiah";
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Messiah";
    private static readonly string InstallDir = Updater.InstallDir;
    private static readonly string CoreExe = Path.Combine(InstallDir, @"Core\Messiah.Core.exe");
    private static readonly string WindowExe = Path.Combine(InstallDir, "Messiah.exe");
    private static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Messiah.lnk");

    /// <summary>The language the installer's window is in (--lang bg or en), else Windows'.</summary>
    private static readonly bool Bg = Language(Environment.GetCommandLineArgs()) == "bg";
    internal static string Language(string[] args)
    {
        var at = Array.IndexOf(args, "--lang");
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
    }
    private static string T(string bg, string en) => Bg ? bg : en;

    // --- The release inside the installer ----------------------------------------------------------------------

    private sealed record Payload(long ZipAt, long ZipLength, byte[] Manifest, byte[] Sig);

    /// <summary>The signed release at the end of this file, if there is one.</summary>
    private static Payload? Read(string file)
    {
        try
        {
            using var f = File.OpenRead(file);
            if (SetupFooter.Find(f) is not var (zipAt, zip, man, sig))
                return null;
            f.Seek(zipAt + zip, SeekOrigin.Begin);
            var manifest = new byte[man];
            f.ReadExactly(manifest);
            var signature = new byte[sig];
            f.ReadExactly(signature);
            return new Payload(zipAt, zip, manifest, signature);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Messiah.Core.exe make-setup &lt;release folder&gt; &lt;installer program&gt;: the graphical installer + the signed
    /// release = Messiah-Setup-&lt;version&gt;.exe in that folder.
    /// </summary>
    public static int Make(string folder, string baseExe)
    {
        var manifest = File.ReadAllBytes(Path.Combine(folder, "manifest.json"));
        var sig = File.ReadAllBytes(Path.Combine(folder, "manifest.sig"));
        var m = Updater.Verify(manifest, Convert.FromBase64String(Encoding.ASCII.GetString(sig).Trim()));
        var zip = Path.Combine(folder, m.Zip);
        var output = Path.Combine(folder, $"Messiah-Setup-{m.Version}.exe");
        using (var o = File.Create(output))
        {
            using (var front = File.OpenRead(baseExe))
                front.CopyTo(o);
            using (var z = File.OpenRead(zip))
                z.CopyTo(o);
            o.Write(manifest);
            o.Write(sig);
            o.Write(SetupFooter.Make(new FileInfo(zip).Length, manifest.Length, sig.Length));
        }
        Console.WriteLine($"{output} ({new FileInfo(output).Length / 1048576} MB), Messiah {m.Version}.");
        return 0;
    }

    /// <summary>Checks the release inside the installer and unpacks it into a new temporary folder.</summary>
    private static (UpdateManifest Manifest, string Folder) Unpack(string self)
    {
        var p = Read(self) ?? throw new InvalidDataException(T("Инсталаторът е повреден: няма пакет.", "The installer is damaged: no package inside."));
        var m = Updater.Verify(p.Manifest, Convert.FromBase64String(Encoding.ASCII.GetString(p.Sig).Trim()));
        var temp = Path.Combine(Path.GetTempPath(), "Messiah-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var zip = Path.Combine(temp, m.Zip);
        using (var f = File.OpenRead(self))
        using (var z = File.Create(zip))
        {
            f.Seek(p.ZipAt, SeekOrigin.Begin);
            var buf = new byte[1 << 20];
            var left = p.ZipLength;
            while (left > 0)
            {
                var n = f.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0)
                    throw new InvalidDataException(T("Инсталаторът е повреден.", "The installer is damaged."));
                z.Write(buf, 0, n);
                left -= n;
            }
        }
        var files = Path.Combine(temp, "files");
        Updater.Unpack(m, zip, files);
        File.Delete(zip);
        return (m, files);
    }

    /// <summary>Messiah.Core.exe check-setup &lt;installer&gt;: the package inside is signed and whole. Installs nothing.</summary>
    public static int Check(string self)
    {
        try
        {
            var (m, folder) = Unpack(self);
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
            Console.WriteLine($"Messiah {m.Version}: подписан, {m.Files.Count} файла съвпадат.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("НЕ Е ВЯРНО: " + ex.Message);
            return 1;
        }
    }

    // --- Installing ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Messiah.Core.exe install-release &lt;folder&gt; [--quiet]: what the graphical installer runs, elevated, from the
    /// guard it took out of its own package. The folder holds the release as it is published (zip, manifest.json,
    /// manifest.sig): everything is checked again here before a file is put in place. Each step is one line of output.
    /// </summary>
    public static int InstallRelease(string folder, string[] args)
    {
        var quiet = args.Contains("--quiet");
        if (!Paths.IsElevated())
            return Fail(T("Нужни са права на администратор.", "Administrator rights are needed."), quiet);
        var temp = Path.Combine(Path.GetTempPath(), "Messiah-setup-" + Guid.NewGuid().ToString("N"));
        var backup = temp + "-previous";
        try
        {
            Say(T("Проверка на подписа и файловете…", "Checking the signature and the files…"));
            var m = Updater.Verify(File.ReadAllBytes(Path.Combine(folder, "manifest.json")),
                Convert.FromBase64String(File.ReadAllText(Path.Combine(folder, "manifest.sig")).Trim()));
            Updater.Unpack(m, Path.Combine(folder, m.Zip), temp);
            Say(T($"Подписан от Messiah, всички {m.Files.Count} файла съвпадат.", $"Signed by Messiah, all {m.Files.Count} files match."));

            Say(T("Спиране на работещия Messiah…", "Stopping the running Messiah…"));
            var hadService = ServiceExists();
            StopService();
            StopWindows();
            // What is there now is kept, to be put back if the new one does not get going.
            if (File.Exists(CoreExe))
                Updater.Copy(InstallDir, backup, _ => { });
            try
            {
                Say(T("Поставяне на файловете…", "Putting the files in place…"));
                Directory.CreateDirectory(InstallDir);
                // Screens of an older version must not stay behind.
                try { Directory.Delete(Path.Combine(InstallDir, "ui"), recursive: true); } catch { }
                Updater.Copy(temp, InstallDir, _ => { });

                Say(T("Записване в Windows…", "Registering with Windows…"));
                using (var run = Registry.LocalMachine.CreateSubKey(RunKey))
                    run.SetValue("Messiah", $"\"{WindowExe}\" --tray");
                MakeShortcut(Shortcut, WindowExe, InstallDir);
                Register(m.Version);
                Say(T("Пускане на пазача…", "Starting the guard…"));
                InstallService();
            }
            catch when (Directory.Exists(backup))
            {
                Say(T("Неуспех: връщане на предишната версия…", "Failed: putting the previous version back…"));
                try
                {
                    StopService();
                    Updater.Copy(backup, InstallDir, _ => { });
                    if (hadService)
                        using (var sc = new ServiceController(ServiceName))
                            sc.Start();
                }
                catch { }
                throw;
            }
            if (!args.Contains("--no-window"))
                // The window as the person who is signed in, not as administrator: explorer starts it with normal rights.
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{WindowExe}\"") { UseShellExecute = false })?.Dispose(); } catch { }
            return Done(T($"Messiah {m.Version} е инсталиран и работи.", $"Messiah {m.Version} is installed and running."), quiet, 0);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message, quiet);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
            try { Directory.Delete(backup, recursive: true); } catch { }
        }
    }

    /// <summary>The installed version, for the installer to say what it replaces.</summary>
    public static Version? InstalledVersion()
    {
        try
        {
            if (!File.Exists(CoreExe))
                return null;
            return Version.TryParse(FileVersionInfo.GetVersionInfo(CoreExe).FileVersion, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
        }
        catch { return null; }
    }

    private static void InstallService()
    {
        var exists = ServiceController.GetServices().Any(s => s.ServiceName.Equals(ServiceName, StringComparison.OrdinalIgnoreCase));
        if (!exists)
            Sc($"create {ServiceName} binPath= \"\\\"{CoreExe}\\\"\" start= auto DisplayName= Messiah");
        else
            Sc($"config {ServiceName} binPath= \"\\\"{CoreExe}\\\"\" start= auto");
        Sc($"description {ServiceName} \"{T("Messiah: следи какво правят програмите с файловете, тайните и мрежата на този компютър.", "Messiah: watches what programs do with the files, secrets and network of this computer.")}\"");
        // Restart after 5 s, 5 s, 30 s if it stops without saying so.
        Sc($"failure {ServiceName} reset= 86400 actions= restart/5000/restart/5000/restart/30000");
        Sc($"failureflag {ServiceName} 1");
        using var sc = new ServiceController(ServiceName);
        sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// The entry in Installed apps. Written by the installer, and by the guard at every start (so an update shows its
    /// version, and an install made by the old script gets one too).
    /// </summary>
    public static void Register(string version)
    {
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", "Messiah");
            k.SetValue("DisplayVersion", version);
            k.SetValue("Publisher", "Messiah Protocol");
            k.SetValue("DisplayIcon", WindowExe);
            k.SetValue("InstallLocation", InstallDir);
            // The window asks (graphically) and then runs "Messiah.Core.exe uninstall --quiet" as administrator.
            k.SetValue("UninstallString", $"\"{WindowExe}\" --uninstall");
            k.SetValue("URLInfoAbout", "https://github.com/" + Updater.Repo);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            if (k.GetValue("InstallDate") == null)
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            long size = 0;
            foreach (var f in Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories))
                size += new FileInfo(f).Length;
            k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
        }
        catch { }
    }

    /// <summary>From the guard at start: only when it runs from Program Files (not a copy someone started by hand).</summary>
    public static void RegisterIfInstalled()
    {
        if (string.Equals(Path.GetFullPath(Environment.ProcessPath ?? ""), CoreExe, StringComparison.OrdinalIgnoreCase))
            Register(Updater.Current.ToString(3));
    }

    // --- Removing --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Messiah.Core.exe uninstall (from Installed apps). A program cannot delete its own file, so it first copies
    /// itself to the temporary folder and continues from there.
    /// </summary>
    public static int Uninstall(string self, string[] args)
    {
        var quiet = args.Contains("--quiet");
        if (!Paths.IsElevated())
            return Elevate(self, args);
        if (Path.GetFullPath(self).StartsWith(InstallDir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            var copy = Path.Combine(Path.GetTempPath(), $"Messiah-uninstall-{Guid.NewGuid():N}.exe");
            File.Copy(self, copy);
            var start = new ProcessStartInfo(copy) { UseShellExecute = false };
            foreach (var a in args)
                start.ArgumentList.Add(a);
            // Wait for it: the window that asked shows the result when this ends.
            using var copyRun = Process.Start(start)!;
            copyRun.WaitForExit();
            return copyRun.ExitCode;
        }
        Console.Title = "Messiah";
        Say(T("Messiah: премахване", "Messiah: remove"));
        if (!Ask(T("Да премахна ли Messiah от този компютър?", "Remove Messiah from this computer?"), true, quiet))
            return Done(T("Нищо не е променено.", "Nothing was changed."), quiet, 1);
        var deleteData = args.Contains("--delete-data") ||
                         Ask(T($"Да изтрия ли и данните му (сигнали, история, настройки в {Paths.DataDir})? Ако ги запазиш, при нова инсталация всичко е както преди.",
                               $"Delete its data too (signals, history, settings in {Paths.DataDir})? If you keep them, a new install continues where this one stopped."), false, quiet);
        try
        {
            StopService();
            // Nothing stays locked without Messiah. If a folder cannot be unlocked, Messiah stays.
            if (FolderLock.UnlockAll(Say) is { Count: > 0 } left)
            {
                try { Sc($"start {ServiceName}"); } catch { }
                return Fail(T($"Тези папки не се отключиха, затова Messiah остава: {string.Join(", ", left)}", $"These folders could not be unlocked, so Messiah stays: {string.Join(", ", left)}"), quiet);
            }
            UndoBlocks();
            RemoveBait();
            try { Sc($"delete {ServiceName}"); } catch { }
            StopWindows();
            using (var run = Registry.LocalMachine.OpenSubKey(RunKey, writable: true))
                run?.DeleteValue("Messiah", throwOnMissingValue: false);
            try { File.Delete(Shortcut); } catch { }
            Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
            DeleteFolder(InstallDir);
            if (deleteData)
                DeleteFolder(Paths.DataDir);
            Say(deleteData ? T("Данните са изтрити.", "The data is deleted.") : T($"Данните остават в {Paths.DataDir}.", $"The data stays in {Paths.DataDir}."));
            // This copy (and the window's copy that asked) go away at the next restart.
            MoveFileEx(self, null, 4 /* MOVEFILE_DELAY_UNTIL_REBOOT */);
            var also = Array.IndexOf(args, "--also-delete");
            if (also >= 0 && also + 1 < args.Length && Path.GetFileName(args[also + 1]).StartsWith("Messiah-uninstall-", StringComparison.OrdinalIgnoreCase))
                MoveFileEx(args[also + 1], null, 4);
            return Done(T("Messiah е премахнат.", "Messiah is removed."), quiet, 0);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message, quiet);
        }
    }

    /// <summary>Programs whose internet Messiah cut get it back: without Messiah nobody would see or undo those rules.</summary>
    private static void UndoBlocks()
    {
        try
        {
            if (!File.Exists(Paths.Database))
                return;
            var store = new Store(Paths.Database);
            var bus = new SignalBus(store, () => new Config());
            foreach (var m in store.Measures(true).Where(m => (string?)m["kind"] == "block"))
            {
                try
                {
                    Reactions.Unblock((long)m["id"]!, store, bus);
                    Say(T("Върнат интернет: ", "Internet back for: ") + m["target"]);
                }
                catch { }
            }
        }
        catch { }
    }

    private static void RemoveBait()
    {
        try
        {
            if (!File.Exists(Paths.ConfigFile))
                return;
            foreach (var g in Config.Load().Guards)
                foreach (var bait in Guard.BaitNames)
                    try { File.Delete(Path.Combine(g.Path, bait)); } catch { }
        }
        catch { }
    }

    // --- Helpers ---------------------------------------------------------------------------------------------------

    private static int Elevate(string self, string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(self) { UseShellExecute = true, Verb = "runas" };
            foreach (var a in args)
                start.ArgumentList.Add(a);
            Process.Start(start)?.Dispose();
            return 0;
        }
        catch
        {
            Console.WriteLine(T("Нужни са права на администратор.", "Administrator rights are needed."));
            return 2;
        }
    }

    private static bool ServiceExists() =>
        ServiceController.GetServices().Any(s => s.ServiceName.Equals(ServiceName, StringComparison.OrdinalIgnoreCase));

    private static void StopService()
    {
        if (!ServiceExists())
            return;
        try { Sc($"failure {ServiceName} reset= 0 actions= \"\""); } catch { } // no self-restart while it is stopped on purpose
        using var sc = new ServiceController(ServiceName);
        sc.Refresh();
        if (sc.Status != ServiceControllerStatus.Stopped)
        {
            if (sc.Status != ServiceControllerStatus.StopPending)
                sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
        }
    }

    private static void StopWindows()
    {
        foreach (var p in Process.GetProcessesByName("Messiah"))
        {
            try
            {
                if ((Native.ImagePath(p.Id) is { } path) && path.StartsWith(InstallDir + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    private static void DeleteFolder(string dir)
    {
        for (var attempt = 0; attempt < 10 && Directory.Exists(dir); attempt++)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch { Thread.Sleep(1000); }
        }
    }

    private static void Sc(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("sc.exe", args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        if (p.ExitCode != 0)
            throw new InvalidOperationException("sc " + args.Split(' ')[0] + ": " + output.Trim());
    }

    private static void Say(string text) => Console.WriteLine(text);

    private static bool Ask(string question, bool yes, bool quiet)
    {
        if (quiet)
            return yes;
        Console.Write(question + (yes ? T(" [Д/н] ", " [Y/n] ") : T(" [д/Н] ", " [y/N] ")));
        var answer = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
        if (answer.Length == 0)
            return yes;
        return answer[0] is 'y' or 'д' or 'd';
    }

    private static int Done(string text, bool quiet, int code)
    {
        Say(text);
        if (!quiet)
        {
            Console.Write(T("Enter затваря прозореца.", "Enter closes this window."));
            Console.ReadLine();
        }
        return code;
    }

    private static int Fail(string text, bool quiet)
    {
        Say(T("Неуспех: ", "Failed: ") + text);
        return Done(T("Нищо друго не е променено.", "Nothing else was changed."), quiet, 1);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? replacement, int flags);

    // A Start menu shortcut, through the same shell object the old install script used (no script is run).
    private static void MakeShortcut(string lnk, string target, string workDir)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            object? shell = null, link = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
                link = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk })!;
                void Set(string name, object value) => link.GetType().InvokeMember(name, System.Reflection.BindingFlags.SetProperty, null, link, new[] { value });
                Set("TargetPath", target);
                Set("WorkingDirectory", workDir);
                Set("Description", "Messiah");
                Set("IconLocation", target + ",0");
                link.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        });
        // The shell's objects live in a single-threaded apartment; the guard's main thread is not one.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed != null)
            throw new InvalidOperationException(T("Прекият път в менюто Старт не се създаде: ", "The Start menu shortcut was not made: ") + failed.Message);
    }
}
