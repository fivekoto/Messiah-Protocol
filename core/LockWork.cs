using System.Security.AccessControl;

namespace Messiah.Core;

/// <summary>
/// Locking or unlocking one folder, which takes Windows a minute when there are many files. How far it is comes from
/// the files themselves: a few hundred of them, picked evenly from the whole folder, are looked at again and again,
/// and the ones whose rights have changed are behind, the others are still ahead.
/// </summary>
internal sealed class LockWork
{
    private const int Picked = 300;
    private readonly object gate = new();
    private List<(FileSystemInfo File, string Before)>? left;
    private int picked;
    private int percent;
    private long askedAt;

    public required string Path { get; init; }
    public required bool On { get; init; }
    public string? Error { get; set; }
    public int StillOpen { get; set; }
    /// <summary>Windows has finished; what is left takes a few seconds.</summary>
    public bool Changed { get; set; }
    public bool Done { get; set; }

    /// <summary>Picks the files. Called before the change.</summary>
    public void Look()
    {
        var chosen = new List<FileSystemInfo>(Picked);
        var random = new Random(1);
        var seen = 0;
        foreach (var f in FolderLock.Within(Path))
        {
            if (chosen.Count < Picked)
                chosen.Add(f);
            else if (random.Next(seen + 1) is var at && at < Picked)
                chosen[at] = f;
            seen++;
        }
        var start = new List<(FileSystemInfo, string)>();
        foreach (var f in chosen)
            if (Rights(f) is { } now && !now.Protected)
                start.Add((f, now.Text));
        lock (gate)
        {
            picked = start.Count;
            left = start;
        }
    }

    /// <summary>0 to 100, or null while the files are being picked. It is 100 only when Windows has finished.</summary>
    public int? Percent
    {
        get
        {
            lock (gate)
            {
                if (Done)
                    return 100;
                if (left == null || picked == 0) // an empty folder, or none of it can be seen
                    return null;
                if (Environment.TickCount64 - askedAt > 200)
                {
                    left.RemoveAll(x => Rights(x.File)?.Text != x.Before);
                    percent = Math.Min(99, (picked - left.Count) * 100 / picked);
                    askedAt = Environment.TickCount64;
                }
                return percent;
            }
        }
    }

    private static (string Text, bool Protected)? Rights(FileSystemInfo f)
    {
        try
        {
            FileSystemSecurity s = f is DirectoryInfo d ? new DirectoryInfo(d.FullName).GetAccessControl(AccessControlSections.Access) : new FileInfo(f.FullName).GetAccessControl(AccessControlSections.Access);
            return (s.GetSecurityDescriptorSddlForm(AccessControlSections.Access), s.AreAccessRulesProtected);
        }
        catch { return null; }
    }
}
