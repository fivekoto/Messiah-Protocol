namespace Messiah.Core;

/// <summary>
/// Folders no program should enter. A process that opens a file inside raises a red signal and,
/// if the folder says so, is stopped. Each folder also gets two bait files with dull names, one that Windows lists
/// before the others and one for after them: a program that reads everything meets a bait first, from either end,
/// and waits there until the guard has decided (see Baits).
/// </summary>
internal sealed class Guard
{
    /// <summary>Windows lists by name and "!" comes before digits and letters; "_" comes after the Latin letters.</summary>
    public static readonly string[] BaitNames = { "!archive_2018_old.txt", "_archive_2019_old.txt" };
    public Baits Baits { get; } = new();
    private readonly Func<Config> config;

    public Guard(Func<Config> config) => this.config = config;

    // When Messiah first saw each guarded folder. File events reach Messiah a moment late, so an event from before
    // the folder was guarded (a file saved just before adding the folder) must not count.
    private readonly Dictionary<string, DateTime> since = new(StringComparer.OrdinalIgnoreCase);

    public (GuardFolder Folder, bool Bait)? Match(string path, DateTime? happened = null)
    {
        foreach (var g in config().Guards)
        {
            if (g.Path.Length < 3)
                continue;
            var root = g.Path.TrimEnd('\\') + "\\";
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                continue;
            if (g.Paused)
                return null;
            DateTime from;
            lock (since)
                from = since.GetValueOrDefault(root, DateTime.MinValue);
            if (happened is { } at && at < from)
                return null;
            return (g, BaitNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase));
        }
        return null;
    }

    /// <summary>The locked folder this is, or is in.</summary>
    public GuardFolder? Locked(string path)
    {
        foreach (var g in config().Guards)
            if (g.Locked && !g.Paused && path.StartsWith(g.Path, StringComparison.OrdinalIgnoreCase) && (path.Length == g.Path.Length || path[g.Path.Length] == '\\'))
                return g;
        return null;
    }

    /// <summary>Whoever opens a bait waits for the guard. Not on a USB disk, which could not be taken out then.</summary>
    public void HoldBait() => Baits.Hold(config().Guards.Where(g => g.Canary && g.Path.Length >= 3 && !g.Paused && !g.Locked && !g.Path.StartsWith(@"\\") && !UsbDrives.Holds(g.Path))
        .SelectMany(g => BaitNames.Select(b => Path.Combine(g.Path, b))));

    /// <summary>
    /// On the list of programs that may enter. A well-known name (explorer.exe, OneDrive.exe) counts only for the
    /// real program, not for any file called that; other names in the list are taken as you wrote them.
    /// </summary>
    public bool Allowed(Proc p) =>
        (p.Name.Equals("Messiah.Core.exe", StringComparison.OrdinalIgnoreCase) && p.Genuine) ||
        (config().GuardAllow.Contains(p.Name, StringComparer.OrdinalIgnoreCase) && (!Trust.Knows(p.Name) || p.Genuine));

    /// <summary>Puts the bait file in each guard folder that wants one. Hidden, so it does not bother you.</summary>
    public void PlantBait()
    {
        // Called whenever the settings are (re)loaded: note when each folder became guarded.
        var roots = config().Guards.Where(g => g.Path.Length >= 3).Select(g => g.Path.TrimEnd('\\') + "\\").ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (since)
        {
            foreach (var gone in since.Keys.Where(k => !roots.Contains(k)).ToList())
                since.Remove(gone);
            foreach (var root in roots)
                since.TryAdd(root, DateTime.Now);
        }
        foreach (var g in config().Guards.Where(g => g.Canary && Directory.Exists(g.Path)))
        {
            foreach (var bait in BaitNames.Select(b => Path.Combine(g.Path, b)).Where(b => !File.Exists(b)))
                try
                {
                    File.WriteAllText(bait, "Old notes. Kept for the archive.\r\n");
                    File.SetAttributes(bait, FileAttributes.Hidden);
                }
                catch { }
        }
    }
}
