using System.Security.AccessControl;
using System.Security.Principal;

namespace Messiah.Core;

/// <summary>
/// A locked folder: Windows itself lets nobody in but administrators and its own services, so there is nothing to
/// outrun. It can never stay locked for good. The way out does not depend on Messiah: opening the folder in Explorer
/// and pressing "Continue" gives it back, "icacls folder /reset /T" as administrator does too, removing Messiah
/// unlocks everything first, and "Messiah.Core.exe unlock" does it by hand.
/// </summary>
internal static class FolderLock
{
    private const InheritanceFlags All = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
    private static readonly SecurityIdentifier Windows = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    // Without a line for it, the owner of a folder may always change its rights, and so may any program the owner runs.
    private static readonly SecurityIdentifier Owner = new("S-1-3-4");
    private static readonly object Gate = new();

    /// <summary>What is being locked or unlocked at this moment.</summary>
    public static volatile LockWork? Now;

    private static void Working(string path, bool on, Action change)
    {
        var work = new LockWork { Path = path, On = on };
        Now = work;
        try
        {
            try { work.Look(); } catch { } // only for the bar
            change();
        }
        finally
        {
            work.Done = true;
            Now = null;
        }
    }

    private static readonly HashSet<string> SeenClosed = new(StringComparer.OrdinalIgnoreCase); // since the guard started

    /// <param name="undo">For the tests, which are not administrators: may put the rights back, and nothing else.</param>
    internal static DirectorySecurity Closed(SecurityIdentifier? undo = null)
    {
        var s = new DirectorySecurity();
        s.SetAccessRuleProtection(true, false);
        void Allow(SecurityIdentifier who, FileSystemRights what) => s.AddAccessRule(new(who, what, All, PropagationFlags.None, AccessControlType.Allow));
        Allow(Windows, FileSystemRights.FullControl);
        Allow(Admins, FileSystemRights.FullControl);
        Allow(Owner, FileSystemRights.ReadPermissions);
        if (undo != null)
            Allow(undo, FileSystemRights.ReadPermissions | FileSystemRights.ChangePermissions);
        return s;
    }

    internal static string Read(string path) =>
        new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);

    private static IEnumerable<FileSystemAccessRule> Rules(FileSystemSecurity s, bool inherited) =>
        s.GetAccessRules(true, inherited, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();

    private static bool LetsIn(FileSystemAccessRule r) =>
        r.AccessControlType == AccessControlType.Allow && r.IdentityReference != Windows && r.IdentityReference != Admins &&
        (r.FileSystemRights & ~(FileSystemRights.ReadPermissions | FileSystemRights.ChangePermissions | FileSystemRights.Synchronize)) != 0;

    public static bool IsClosed(string path) => IsClosed(new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access));

    private static bool IsClosed(DirectorySecurity s) => s.AreAccessRulesProtected && !Rules(s, true).Any(LetsIn);

    public static void Close(string path, SecurityIdentifier? undo = null) => new DirectoryInfo(path).SetAccessControl(Closed(undo));

    /// <summary>The rights from before. If they are not known, the ones of the folder it is in.</summary>
    public static void Open(string path, string? before)
    {
        var back = new DirectorySecurity();
        back.SetAccessRuleProtection(false, false);
        try
        {
            if (before != null)
            {
                var old = new DirectorySecurity();
                old.SetSecurityDescriptorSddlForm(before, AccessControlSections.Access);
                if (!IsClosed(old))
                {
                    back.SetAccessRuleProtection(old.AreAccessRulesProtected, false);
                    foreach (var r in Rules(old, old.AreAccessRulesProtected))
                        back.AddAccessRule(r);
                }
            }
        }
        catch (ArgumentException) { } // not readable: the rights of the folder it is in
        new DirectoryInfo(path).SetAccessControl(back);
    }

    private static bool Inside(string path, string root) =>
        root.Length > 2 && (path.TrimEnd('\\') + "\\").StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why this folder must not be locked, or null. Windows, programs and sync need some folders at all times.</summary>
    public static string? WhyNot(string path)
    {
        if (path.StartsWith(@"\\") || !Directory.Exists(path))
            return T("Няма такава папка на този компютър.");
        var drive = new DriveInfo(path[..1]);
        if (drive.DriveType != DriveType.Fixed || UsbDrives.Holds(path) || drive.DriveFormat is not ("NTFS" or "ReFS"))
            return T("Заключват се само папки на вътрешен диск. На флашка или външен диск ключалката не пази: на друг компютър не важи.");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return T("Това е връзка към друга папка. Избери самата папка.");
        var needed = new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }
            .Select(Environment.GetFolderPath).Append(Paths.DataDir).Append(AppContext.BaseDirectory).Where(p => p.Length > 3).ToList();
        var homes = People.Profiles.Select(p => p.Home.TrimEnd('\\')).ToList();
        if (path.Length <= 3 || needed.Any(n => Inside(path, n) || Inside(n, path)) || homes.Any(h => Inside(h, path) || Inside(path, h + @"\AppData")) ||
            People.PersonalRoots.Any(r => Inside(r.Root, path)))
            return T("Windows и програмите ползват тази папка постоянно и без нея няма да работят. Избери папка вътре в нея, например Документи\\Договори.");
        if (homes.Any(h => path.StartsWith(h + @"\OneDrive", StringComparison.OrdinalIgnoreCase)))
            return T("Тази папка се пази и в облака. Заключена няма да може да се обновява, затова избери папка извън OneDrive.");
        return null;
    }

    /// <summary>How many things inside have rights of their own and so stay open. Looks for a few seconds at most.</summary>
    internal static int StillOpen(string path)
    {
        var n = 0;
        var until = Environment.TickCount64 + 3000;
        foreach (var x in Within(path))
        {
            if (Environment.TickCount64 > until)
                break;
            try
            {
                FileSystemSecurity s = x is DirectoryInfo d ? d.GetAccessControl(AccessControlSections.Access) : ((FileInfo)x).GetAccessControl(AccessControlSections.Access);
                if (Rules(s, true).Any(LetsIn))
                    n++;
            }
            catch { }
        }
        return n;
    }

    internal static IEnumerable<FileSystemInfo> Within(string path) => new DirectoryInfo(path).EnumerateFileSystemInfos("*",
        new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint });

    /// <summary>A program holds a file here open (a document being written): locking now would make its next save fail.</summary>
    internal static bool InUse(string path)
    {
        foreach (var f in Within(path).OfType<FileInfo>().Take(3000))
            try
            {
                using var _ = new FileStream(f.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 1);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32) { return true; }
            catch { }
        return false;
    }

    /// <summary>
    /// Makes each folder what the settings say: locked, or open while on pause. Everything is read from the folder
    /// itself, so a stop in the middle is finished the next time. The errors are returned, by folder.
    /// </summary>
    public static Dictionary<string, string> Sync(Func<Config> config, Action<Action<Config>> change, Action<GuardFolder> outside, SecurityIdentifier? undo = null)
    {
        var failed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        lock (Gate)
            foreach (var g in config().Guards.Where(g => g.Locked || g.Rights != null).ToList())
            {
                void Set(Action<GuardFolder> to) => change(c => c.Guards.Where(x => x.Path.Equals(g.Path, StringComparison.OrdinalIgnoreCase)).ToList().ForEach(to));
                try
                {
                    if (!Directory.Exists(g.Path))
                        continue;
                    var closed = IsClosed(g.Path);
                    if (g.Locked && !g.Paused)
                    {
                        if (closed)
                        {
                            SeenClosed.Add(g.Path);
                            continue;
                        }
                        var now = Read(g.Path);
                        if (SeenClosed.Remove(g.Path) || (g.Rights != null && g.Rights != now))
                        {
                            // An administrator opened it past Messiah, most likely you in Explorer. Never fight over it.
                            Working(g.Path, false, () => Open(g.Path, g.Rights));
                            Set(x => { x.Locked = false; x.Rights = null; });
                            outside(g);
                            continue;
                        }
                        if (g.PausedUntil != null && InUse(g.Path))
                        {
                            Set(x => x.PausedUntil = DateTime.Now.AddMinutes(5));
                            continue;
                        }
                        Set(x => x.Rights = now); // first, so that they are never lost
                        Working(g.Path, true, () => Close(g.Path, undo));
                        if (!IsClosed(g.Path))
                            throw new InvalidOperationException(T("Windows не прие ключалката."));
                        SeenClosed.Add(g.Path);
                        Set(x => x.PausedUntil = null);
                    }
                    else if (closed || g.Rights != null)
                    {
                        SeenClosed.Remove(g.Path);
                        // Also when the folder itself looks open: a big one takes a minute, and after a stop in the middle
                        // the files inside are locked already and the folder is not yet.
                        Working(g.Path, false, () => Open(g.Path, g.Rights));
                        if (IsClosed(g.Path))
                            throw new InvalidOperationException(T("Windows не прие отключването."));
                        Set(x => x.Rights = null);
                    }
                }
                catch (Exception ex) { failed[g.Path] = ex.Message; }
            }
        return failed;
    }

    /// <summary>Unlocks everything in the settings, or one folder. Without the service: for removing Messiah and by hand.</summary>
    public static List<string> UnlockAll(Action<string> say, string? only = null)
    {
        var left = new List<string>();
        var config = File.Exists(Paths.ConfigFile) ? Config.Load() : new Config();
        foreach (var g in config.Guards.Where(g => (g.Locked || g.Rights != null) && (only == null || g.Path.Equals(only, StringComparison.OrdinalIgnoreCase))))
            try
            {
                if (Directory.Exists(g.Path) && (g.Rights != null || IsClosed(g.Path)))
                    Open(g.Path, g.Rights);
                g.Locked = false;
                g.Rights = null;
                say(T($"Отключена: {g.Path}"));
            }
            catch (Exception ex)
            {
                left.Add(g.Path);
                say($"{g.Path}: {ex.Message}");
            }
        if (File.Exists(Paths.ConfigFile))
            config.Save();
        // Locked by a Messiah whose settings are lost.
        if (only != null && left.Count == 0 && Directory.Exists(only) && IsClosed(only))
        {
            Open(only, null);
            say(T($"Отключена: {only}"));
        }
        return left;
    }
}
