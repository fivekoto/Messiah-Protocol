namespace Messiah.Core;

/// <summary>
/// Folders no program should enter. A process that opens a file inside raises a red signal and,
/// if the folder says so, is stopped. Each folder also gets a bait file with a dull name:
/// a program that reads everything in the folder opens it.
/// </summary>
internal sealed class Guard
{
    public const string BaitName = "_archive_2019_old.txt";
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
            return (g, Path.GetFileName(path).Equals(BaitName, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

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
            var bait = Path.Combine(g.Path, BaitName);
            if (File.Exists(bait))
                continue;
            try
            {
                File.WriteAllText(bait, "Old notes. Kept for the archive.\r\n");
                File.SetAttributes(bait, FileAttributes.Hidden);
            }
            catch { }
        }
    }
}
