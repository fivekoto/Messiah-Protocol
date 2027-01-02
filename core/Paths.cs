using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace Messiah.Core;

/// <summary>Where Messiah keeps its data, and where the people of this computer keep theirs.</summary>
internal static class Paths
{
    public static string DataDir { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Messiah");

    /// <summary>Only for the check before a release: a throw-away folder instead of the real data.</summary>
    public static void UseTestFolder(string dir) => DataDir = dir;

    public static string Database => Path.Combine(DataDir, "messiah.db");
    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string LogFile => Path.Combine(DataDir, "logs", $"core-{DateTime.Now:yyyyMMdd}.log");

    /// <summary>
    /// Creates the data folder for SYSTEM and administrators only. What Messiah knows (which program opened which file,
    /// who it talked to, the devices at home) would be a gift to any other program; the window asks the guard instead.
    /// </summary>
    public static void EnsureDataDir()
    {
        Directory.CreateDirectory(Path.Combine(DataDir, "logs"));
        if (!IsElevated())
            return;
        try
        {
            Close(DataDir, readable: PutByAdmin(Path.Combine(DataDir, OpenRecords)));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(T("Правата на папката не се зададоха: ") + ex.Message);
        }
    }

    /// <summary>
    /// For whoever works on Messiah itself: an empty file with this name in the data folder leaves the records open to
    /// read on this computer. Only an administrator can put it there. Without it they are closed.
    /// </summary>
    public const string OpenRecords = "open-records";

    /// <summary>The folder could have been made by anyone before Messiah came, so it is not enough that the file is there.</summary>
    internal static bool PutByAdmin(string file)
    {
        try
        {
            return File.Exists(file) && new FileInfo(file).GetAccessControl(System.Security.AccessControl.AccessControlSections.Owner)
                .GetOwner(typeof(System.Security.Principal.SecurityIdentifier))?.Value is "S-1-5-18" or "S-1-5-32-544";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.AccessControl.PrivilegeNotHeldException) { return false; }
    }

    /// <summary>Also for what is in it already: it was open to read until 2.0.13.</summary>
    internal static void Close(string dir, bool readable = false)
    {
        var info = new DirectoryInfo(dir);
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        if (readable)
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(sec);
    }

    /// <summary>False when the data is there but this program may not read it.</summary>
    public static bool CanRead()
    {
        try { if (Directory.Exists(DataDir)) _ = Directory.EnumerateFileSystemEntries(DataDir).Any(); return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator) || id.IsSystem;
    }
}

/// <summary>A person's profile: their folders and their registry hive (when they are signed in).</summary>
internal sealed record UserProfile(string Sid, string Home, RegistryKey? Hive);

/// <summary>Personal folders of every person on this computer. Messiah runs as a service, so not just "the current user".</summary>
internal static class People
{
    private static readonly object Gate = new();
    private static DateTime loadedAt = DateTime.MinValue;
    private static List<(string Root, string Label)> roots = new();
    private static List<UserProfile> profiles = new();

    // Explorer's names for the personal folders, as kept in each user's "User Shell Folders".
    private static readonly (string Value, string Label)[] ShellFolders =
    {
        ("Personal", "Документи"),
        ("Desktop", "Работен плот"),
        ("My Pictures", "Снимки"),
        ("My Video", "Видео"),
        ("My Music", "Музика"),
        ("{374DE290-123F-4565-9164-39C4925E467B}", "Изтеглени"),
    };

    private static readonly (string Name, string Label)[] DefaultFolders =
    {
        ("Documents", "Документи"), ("Desktop", "Работен плот"), ("Pictures", "Снимки"),
        ("Videos", "Видео"), ("Music", "Музика"), ("Downloads", "Изтеглени"),
    };

    public static IReadOnlyList<(string Root, string Label)> PersonalRoots
    {
        get { Refresh(); lock (Gate) return roots; }
    }

    public static IReadOnlyList<UserProfile> Profiles
    {
        get { Refresh(); lock (Gate) return profiles; }
    }

    private static void Refresh()
    {
        lock (Gate)
        {
            if (DateTime.UtcNow - loadedAt < TimeSpan.FromMinutes(5))
                return;
            loadedAt = DateTime.UtcNow;
            var found = new List<(string, string)>();
            var people = new List<UserProfile>();
            foreach (var (sid, home) in ProfileList())
            {
                RegistryKey? hive = null;
                try { hive = Registry.Users.OpenSubKey(sid); } catch { }
                people.Add(new UserProfile(sid, home, hive));

                foreach (var (name, label) in DefaultFolders)
                    found.Add((Path.Combine(home, name), label));
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(home, "OneDrive*"))
                        found.Add((dir, "OneDrive"));
                }
                catch { }
                using var shell = hive?.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
                if (shell == null)
                    continue;
                foreach (var (value, label) in ShellFolders)
                {
                    if (shell.GetValue(value, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw)
                        continue;
                    var path = raw.Replace("%USERPROFILE%", home, StringComparison.OrdinalIgnoreCase);
                    if (!path.Contains('%'))
                        found.Add((path, label));
                }
            }
            roots = found
                .Where(r => r.Item1.Length > 3)
                .Select(r => (r.Item1.TrimEnd('\\') + "\\", r.Item2))
                .DistinctBy(r => r.Item1, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(r => r.Item1.Length)
                .ToList();
            foreach (var old in profiles)
                old.Hive?.Dispose();
            profiles = people;
        }
    }

    /// <summary>Real people only: no service profiles.</summary>
    private static IEnumerable<(string Sid, string Home)> ProfileList()
    {
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (list == null)
            yield break;
        foreach (var sid in list.GetSubKeyNames())
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal))
                continue;
            using var key = list.OpenSubKey(sid);
            if (key?.GetValue("ProfileImagePath") is string home && Directory.Exists(home))
                yield return (sid, home);
        }
    }

    public static bool IsPersonal(string path) => Label(path) != null;

    public static string? Label(string path)
    {
        foreach (var (root, label) in PersonalRoots)
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return label;
        return null;
    }

    /// <summary>Path with the private part replaced: C:\Users\Ivan\Documents\x.pdf becomes &lt;Документи&gt;\x.pdf.</summary>
    public static string Short(string path)
    {
        foreach (var (root, label) in PersonalRoots)
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return "<" + T(label) + ">\\" + path[root.Length..];
        foreach (var p in Profiles)
            if (path.StartsWith(p.Home + "\\", StringComparison.OrdinalIgnoreCase))
                return T("<профил>") + path[p.Home.Length..];
        return path;
    }
}
