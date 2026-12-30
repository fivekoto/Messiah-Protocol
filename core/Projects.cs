using System.Collections.Concurrent;

namespace Messiah.Core;

/// <summary>
/// Files deleted from a project (code, pictures, scenes) on any disk, not only from the personal folders. What tools
/// make again by themselves (packages, build output, caches, temporary folders) is not counted.
/// </summary>
internal static class Projects
{
    private static readonly HashSet<string> MadeAgain = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "dist", "build", "out", "target", "packages", "coverage", "temp", "tmp", "logs",
        "__pycache__", "venv", ".venv", ".git", ".hg", ".svn", ".vs", ".idea", ".next", ".nuxt", ".cache", ".gradle", ".turbo",
        ".pytest_cache", ".mypy_cache", ".parcel-cache", "PackageCache", "Artifacts", "Intermediate", "DerivedDataCache", "Binaries",
        "AppData", "ProgramData", "Program Files", "Program Files (x86)", "Windows", "$Recycle.Bin", "$WINDOWS.~BT",
        "System Volume Information", "WindowsApps",
    };

    // A folder that holds one of these is a project.
    private static readonly string[] Marks = { ".git", ".hg", ".svn", "package.json", "Cargo.toml", "pyproject.toml", "go.mod", "ProjectSettings" };
    private static readonly string[] MarkTypes = { ".sln", ".slnx", ".csproj", ".uproject", ".vcxproj" };

    /// <summary>Only looks at the name, so it can be asked for every file.</summary>
    public static bool Counts(string path)
    {
        if (path.Length < 4 || path[1] != ':')
            return false;
        var from = 3;
        for (var at = path.IndexOf('\\', from); at > 0; at = path.IndexOf('\\', from))
        {
            if (MadeAgain.GetAlternateLookup<ReadOnlySpan<char>>().Contains(path.AsSpan(from, at - from)))
                return false;
            from = at + 1;
        }
        return from > 3 && !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !path.EndsWith('~') && !path.EndsWith(".lock", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The project this deleted file itself gives away: when a whole project goes, its marks go too.</summary>
    public static string? RootFromMark(string path)
    {
        var git = path.IndexOf(@"\.git\", StringComparison.OrdinalIgnoreCase);
        if (git > 2)
            return Path.GetFileName(path) is "HEAD" or "config" or "index" && path.IndexOf('\\', git + 6) < 0 && !InMadeAgain(path[..git]) ? path[..git] : null;
        var name = Path.GetFileName(path);
        var isMark = Marks.Contains(name, StringComparer.OrdinalIgnoreCase) || MarkTypes.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
        return isMark && Counts(path) ? Path.GetDirectoryName(path) : null;
    }

    private static bool InMadeAgain(string folder) => !Counts(folder + @"\x");

    /// <summary>The outermost project around the file, or null. Asks the disk, so only when many files are gone.</summary>
    public static string? RootOf(string path, IReadOnlyCollection<string> known, Dictionary<string, bool> asked)
    {
        string? root = null;
        for (var dir = Path.GetDirectoryName(path); dir is { Length: > 3 }; dir = Path.GetDirectoryName(dir))
        {
            if (HoldsEverything(dir))
                break; // and so does all above it
            if (!asked.TryGetValue(dir, out var yes))
                asked[dir] = yes = known.Contains(dir, StringComparer.OrdinalIgnoreCase) || HasMark(dir);
            if (yes)
                root = dir;
        }
        return root;
    }

    /// <summary>
    /// Someone's whole profile, or their Desktop or Documents. One stray package.json there does not make a project of
    /// everything they have: programs keep their own files in the profile and clear them all the time.
    /// </summary>
    private static bool HoldsEverything(string dir) =>
        People.Profiles.Any(p => Inside(p.Home.TrimEnd('\\'), dir)) || People.PersonalRoots.Any(r => r.Root.AsSpan().TrimEnd('\\').Equals(dir, StringComparison.OrdinalIgnoreCase));

    private static bool HasMark(string dir)
    {
        try
        {
            return Directory.Exists(dir) && (Marks.Any(m => Path.Exists(Path.Combine(dir, m))) ||
                Directory.EnumerateFiles(dir).Any(f => MarkTypes.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)));
        }
        catch { return false; }
    }

    /// <summary>Temporary folders where a link to a project can lie. Tests put their own here.</summary>
    internal static Func<IEnumerable<string>> TempFolders = () =>
        People.Profiles.Select(p => Path.Combine(p.Home, @"AppData\Local\Temp"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"));

    /// <summary>
    /// Links in the temporary folders. A program that empties such a folder and goes through a link deletes the real
    /// files at its other end. Never goes through a link itself, and gives up after two seconds.
    /// </summary>
    public static List<(string Link, string Target)> Links()
    {
        var found = new List<(string, string)>();
        var until = Environment.TickCount64 + 2000;
        var next = new Queue<(string Dir, int Depth)>(TempFolders().Select(t => (t, 0)));
        while (next.Count > 0 && found.Count < 200 && Environment.TickCount64 < until)
        {
            var (dir, depth) = next.Dequeue();
            try
            {
                foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (d.LinkTarget is { } target)
                            found.Add((d.FullName, Path.GetFullPath(target, dir).TrimEnd('\\')));
                    }
                    else if (depth < 3)
                        next.Enqueue((d.FullName, depth + 1));
            }
            catch { }
        }
        return found;
    }

    public static bool Inside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Files made a short while ago by anyone: a tool that cleans up after itself loses nothing of yours.</summary>
internal sealed class JustMade
{
    private readonly ConcurrentDictionary<string, long> at = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string path)
    {
        if (at.Count > 20_000)
            at.Clear();
        at[path] = Environment.TickCount64;
    }

    public bool Has(string path) => at.TryGetValue(path, out var t) && Environment.TickCount64 - t < 3_600_000;
}
