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
    private const string Magic = "MSETUP01";
    private const int FooterSize = 8 + 3 * 8;
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Messiah";
    private static readonly string InstallDir = Updater.InstallDir;
    private static readonly string CoreExe = Path.Combine(InstallDir, @"Core\Messiah.Core.exe");
    private static readonly string WindowExe = Path.Combine(InstallDir, "Messiah.exe");
    private static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Messiah.lnk");

    private static bool Bg => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "bg";
    private static string T(string bg, string en) => Bg ? bg : en;

    // --- The release inside the installer ----------------------------------------------------------------------

    private sealed record Payload(long ZipAt, long ZipLength, byte[] Manifest, byte[] Sig);

    /// <summary>The signed release at the end of this file, if there is one.</summary>
    private static Payload? Read(string file)
    {
        try
        {
            using var f = File.OpenRead(file);
            if (f.Length < FooterSize)
                return null;
            f.Seek(-FooterSize, SeekOrigin.End);
            var footer = new byte[FooterSize];
            f.ReadExactly(footer);
            if (Encoding.ASCII.GetString(footer, 0, 8) != Magic)
                return null;
            var zip = BitConverter.ToInt64(footer, 8);
            var man = BitConverter.ToInt64(footer, 16);
            var sig = BitConverter.ToInt64(footer, 24);
            var zipAt = f.Length - FooterSize - sig - man - zip;
            if (zip <= 0 || man is <= 0 or > 1 << 20 || sig is <= 0 or > 4096 || zipAt <= 0)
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

    /// <summary>Is this file an installer (the guard with a release at its end)? Only asked when not started as Messiah.Core.exe.</summary>
    public static bool IsInstaller(string? self) =>
        self != null && !Path.GetFileName(self).Equals("Messiah.Core.exe", StringComparison.OrdinalIgnoreCase) && Read(self) != null;

    /// <summary>Messiah.Core.exe make-setup &lt;release folder&gt;: this program + the release = Messiah-Setup.exe in that folder.</summary>
    public static int Make(string folder)
    {
        var manifest = File.ReadAllBytes(Path.Combine(folder, "manifest.json"));
        var sig = File.ReadAllBytes(Path.Combine(folder, "manifest.sig"));
        var m = Updater.Verify(manifest, Convert.FromBase64String(Encoding.ASCII.GetString(sig).Trim()));
        var zip = Path.Combine(folder, m.Zip);
        var output = Path.Combine(folder, "Messiah-Setup.exe");
        using (var o = File.Create(output))
        {
            using (var self = File.OpenRead(Environment.ProcessPath!))
                self.CopyTo(o);
            using (var z = File.OpenRead(zip))
                z.CopyTo(o);
            o.Write(manifest);
            o.Write(sig);
            o.Write(Encoding.ASCII.GetBytes(Magic));
            o.Write(BitConverter.GetBytes(new FileInfo(zip).Length));
            o.Write(BitConverter.GetBytes((long)manifest.Length));
            o.Write(BitConverter.GetBytes((long)sig.Length));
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

    /// <summary>Messiah-Setup.exe --check: the package is signed and whole. Installs nothing.</summary>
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

    public static int Install(string self, string[] args)
    {
        var quiet = args.Contains("--quiet");
        if (!Paths.IsElevated())
            return Elevate(self, args);
        Console.Title = "Messiah";
        Say(T("Messiah: инсталиране", "Messiah: install"));
        Say(T("Проверка на подписа и файловете…", "Checking the signature and the files…"));
        UpdateManifest m;
        string files;
        try
        {
            (m, files) = Unpack(self);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message, quiet);
        }
        var temp = Path.GetDirectoryName(files)!;
        try
        {
            var installed = InstalledVersion();
            var version = Version.Parse(m.Version);
            Say(T($"Пакетът е подписан от Messiah и е цял: версия {m.Version}.", $"The package is signed by Messiah and complete: version {m.Version}."));
            if (installed != null)
                Say(T($"Инсталирана е {installed.ToString(3)}: ще бъде заменена. Данните и настройките остават.",
                      $"{installed.ToString(3)} is installed: it will be replaced. Data and settings stay."));
            if (installed != null && installed > version &&
                !Ask(T("Инсталираната версия е по-нова. Да я заменя ли с по-старата?", "The installed version is newer. Replace it with the older one?"), false, quiet))
                return Done(T("Нищо не е променено.", "Nothing was changed."), quiet, 1);
            if (!quiet && !Ask(T($"Да инсталирам ли Messiah {m.Version}?", $"Install Messiah {m.Version}?"), true, quiet))
                return Done(T("Нищо не е променено.", "Nothing was changed."), quiet, 1);

            StopService();
            StopWindows();
            Directory.CreateDirectory(InstallDir);
            // Screens of an older version must not stay behind.
            try { Directory.Delete(Path.Combine(InstallDir, "ui"), recursive: true); } catch { }
            Updater.Copy(files, InstallDir, _ => { });
            Say(T("Файловете са в ", "The files are in ") + InstallDir);

            using (var run = Registry.LocalMachine.CreateSubKey(RunKey))
                run.SetValue("Messiah", $"\"{WindowExe}\" --tray");
            MakeShortcut(Shortcut, WindowExe, InstallDir);
            Register(m.Version);
            InstallService();
            Say(T("Пазачът работи като услуга на Windows.", "The guard runs as a Windows service."));
            // The window as the person who is signed in, not as administrator: explorer starts it with normal rights.
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{WindowExe}\"") { UseShellExecute = false }); } catch { }
            return Done(T("Готово. Messiah работи; иконата му е до часовника. Премахва се от Инсталирани приложения.",
                          "Done. Messiah is running; its icon is by the clock. Remove it from Installed apps."), quiet, 0);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message, quiet);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    private static Version? InstalledVersion()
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
            k.SetValue("UninstallString", $"\"{CoreExe}\" uninstall");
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
            Process.Start(start)!.Dispose();
            return 0;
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
            // This copy goes away at the next restart.
            MoveFileEx(self, null, 4 /* MOVEFILE_DELAY_UNTIL_REBOOT */);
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
                try { File.Delete(Path.Combine(g.Path, Guard.BaitName)); } catch { }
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

    private static void StopService()
    {
        if (!ServiceController.GetServices().Any(s => s.ServiceName.Equals(ServiceName, StringComparison.OrdinalIgnoreCase)))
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
