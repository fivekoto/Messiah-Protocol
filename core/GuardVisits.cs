namespace Messiah.Core;

/// <summary>
/// What the allowed programs read in guarded folders: Explorer, the search, those you allowed yourself. They raise no
/// signal for it, but something harmful inside Explorer looks just like you, so you can see here what was read and when.
/// Counts only, by day: no file names. Kept in memory and written once a minute.
/// </summary>
internal sealed class GuardVisits
{
    public const int KeepDays = 31;
    private const int MaxOpen = 20_000, MaxFiles = 50_000;

    private readonly object gate = new();
    // Opened and not yet known to be read: handle → who and what.
    private readonly Dictionary<ulong, (Proc P, string Path, string Folder)> open = new();
    private readonly HashSet<(int Pid, ulong File)> mapped = new();
    private readonly HashSet<(string Folder, string Image, string Path)> seen = new();
    private readonly Dictionary<(string Folder, string Image), (long Files, DateTime Last)> fresh = new();
    private DateTime day = DateTime.Today, savedAt = DateTime.UtcNow;

    public bool Any => open.Count > 0;

    public void Opened(ulong handle, Proc p, string path, string folder)
    {
        lock (gate)
        {
            if (open.Count >= MaxOpen)
                open.Clear();
            open[handle] = (p, path, folder);
        }
    }

    /// <summary>The file was read: who and what, once per opening.</summary>
    public (Proc P, string Path, string Folder)? Read(ulong handle)
    {
        lock (gate)
            return open.Remove(handle, out var f) ? f : null;
    }

    public void Mapped(int pid, ulong file)
    {
        lock (gate)
        {
            if (mapped.Count >= MaxOpen)
                mapped.Clear();
            mapped.Add((pid, file));
        }
    }

    /// <summary>Closed: it counts as read when it was mapped into memory.</summary>
    public (Proc P, string Path, string Folder)? Closed(ulong handle, ulong file)
    {
        lock (gate)
            return open.Remove(handle, out var f) && mapped.Contains((f.P.Pid, file)) ? f : null;
    }

    public void Count(string folder, string image, string path, DateTime now)
    {
        lock (gate)
        {
            if (seen.Count >= MaxFiles)
                seen.Clear();
            var key = (folder.ToLowerInvariant(), image.ToLowerInvariant());
            var one = seen.Add((key.Item1, key.Item2, path.ToLowerInvariant())) ? 1 : 0;
            fresh[key] = (fresh.GetValueOrDefault(key).Files + one, now);
        }
    }

    public void Save(Store store, bool now = false)
    {
        lock (gate)
        {
            var newDay = day != DateTime.Today;
            if (!now && !newDay && DateTime.UtcNow - savedAt < TimeSpan.FromMinutes(1))
                return;
            savedAt = DateTime.UtcNow;
            store.AddVisits(day, fresh.Select(f => (f.Key.Folder, f.Key.Image, f.Value.Files, f.Value.Last)).ToList());
            fresh.Clear();
            if (newDay)
            {
                day = DateTime.Today;
                seen.Clear();
                mapped.Clear();
            }
        }
    }

    /// <summary>For the window: by folder and program, today and in the last days.</summary>
    public static object View(Store store, int days) =>
        store.Visits(DateTime.Today.AddDays(1 - Math.Clamp(days, 1, KeepDays)), DateTime.Today)
            .Select(v => new { v.Folder, v.Image, Program = Path.GetFileName(v.Image), v.Today, v.Files, v.Last }).ToList();
}
