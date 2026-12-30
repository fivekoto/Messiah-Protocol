using System.Collections.Concurrent;
using System.Net;

namespace Messiah.Core;

/// <summary>
/// What each AI tool did, by day, together with everything it started: files read, changed and deleted by place, whom
/// it sent to, what it ran and which signals it raised. Only counts and names of folders: no contents, no file names.
/// Counted in memory and written every few minutes. It raises no signals.
/// </summary>
internal sealed class AiWork
{
    public const int KeepDays = 31;
    // The files already counted today, as numbers. When there are more, counting starts over and may count one twice.
    private const int MaxFiles = 100_000, MaxFolders = 20_000, MaxOpen = 20_000, MaxLinks = 5000;

    private readonly object gate = new();
    /// <summary>Which tool a process works for. Asked for every written file, so without a lock; the ended stay for late events.</summary>
    private readonly ConcurrentDictionary<int, string> toolOf = new();
    private readonly HashSet<ulong> seen = new();
    private readonly Dictionary<(string Tool, string Kind, string Dir), long> files = new();
    private readonly Dictionary<(string Tool, string Kind, string Place), long> other = new();
    private readonly Dictionary<(string Tool, IPAddress With), (long Sent, long Received)> talks = new();
    private readonly Dictionary<string, long> last = new();
    // Opened and not yet known to be read: handle → who and what.
    private readonly Dictionary<ulong, (int Pid, string Tool, string Path)> open = new();
    private readonly HashSet<(int Pid, ulong File)> mapped = new();
    /// <summary>Folders made in a temporary folder: some of them turn into links to elsewhere.</summary>
    private readonly Dictionary<string, string> madeInTemp = new(StringComparer.OrdinalIgnoreCase);
    private DateTime day = DateTime.Today, savedAt = DateTime.UtcNow;

    public void Works(int pid, string? tool)
    {
        if (tool != null)
            toolOf[pid] = tool;
        else
            toolOf.TryRemove(pid, out _);
    }

    public string? Tool(int pid) => toolOf.TryGetValue(pid, out var t) ? t : null;

    /// <summary>Forgets the ended. Called now and then.</summary>
    public void Prune(Func<int, bool> known)
    {
        foreach (var pid in toolOf.Keys.Where(p => !known(p)).ToList())
            toolOf.TryRemove(pid, out _);
    }

    /// <summary>Your folders and your projects; not what tools make again by themselves, nor the insides of programs.</summary>
    private static bool Counts(string path) => People.IsPersonal(path) ? Rules.IsPersonalData(path) : Projects.Counts(path);

    // Windows names a write by the file object, and these are used again: a write to something else can come under the
    // name of a file that was only asked for. So the disk is asked, once per file.
    internal Func<string, bool> Written = path =>
    {
        try
        {
            var f = new FileInfo(path);
            var since = DateTime.UtcNow.AddMinutes(-10);
            return f.Exists && (f.LastWriteTimeUtc > since || f.CreationTimeUtc > since);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    };
    /// <summary>Asked for and not really written. Forgotten at every save, so a later real change counts.</summary>
    private readonly HashSet<ulong> notWritten = new();

    // --- Files: all of these come from the event thread --------------------------------------------

    public void Opened(ulong handle, int pid, string path, bool tells)
    {
        if (Tool(pid) is not { } tool || !Counts(path))
            return;
        // Folders are opened too. Nothing is ever read from one, but without telling opened from read it is a guess.
        if (!tells)
        {
            if (Path.GetExtension(path).Length > 0)
                Count(tool, "read", path);
            return;
        }
        lock (gate)
        {
            if (open.Count >= MaxOpen)
                open.Clear();
            open[handle] = (pid, tool, path);
        }
    }

    public void Read(ulong handle)
    {
        if (open.Count == 0)
            return;
        lock (gate)
            if (open.Remove(handle, out var f))
                Count(f.Tool, "read", f.Path);
    }

    public void Mapped(int pid, ulong file)
    {
        if (open.Count == 0 || Tool(pid) == null)
            return;
        lock (gate)
        {
            if (mapped.Count >= MaxOpen)
                mapped.Clear();
            mapped.Add((pid, file));
        }
    }

    public void Closed(ulong handle, ulong file)
    {
        if (open.Count == 0)
            return;
        lock (gate)
            if (open.Remove(handle, out var f) && mapped.Contains((f.Pid, file)))
                Count(f.Tool, "read", f.Path);
    }

    public void Changed(int pid, string path)
    {
        if (Tool(pid) is { } tool && Counts(path))
            Count(tool, "changed", path);
    }

    public void Deleted(int pid, string path)
    {
        if (Tool(pid) is { } tool && Counts(path))
            Count(tool, "deleted", path);
    }

    private void Count(string tool, string kind, string path)
    {
        lock (gate)
        {
            if (seen.Count >= MaxFiles)
                seen.Clear();
            var number = Number(tool, kind, path);
            if (!seen.Contains(number) && kind == "changed" && (notWritten.Contains(number) || !Written(path)))
            {
                if (notWritten.Count < MaxFiles)
                    notWritten.Add(number);
                return;
            }
            last[tool] = Now();
            if (!seen.Add(number))
                return;
            var key = (tool, kind, Path.GetDirectoryName(path) ?? path);
            if (files.Count >= MaxFolders && !files.ContainsKey(key))
                key = (tool, kind, Path.GetPathRoot(path) ?? "");
            files[key] = files.GetValueOrDefault(key) + 1;
        }
    }

    private static ulong Number(string tool, string kind, string path)
    {
        var h = 14695981039346656037UL;
        foreach (var part in new[] { tool, kind, path })
        {
            foreach (var c in part)
                h = (h ^ char.ToLowerInvariant(c)) * 1099511628211UL;
            h = (h ^ 0xffff) * 1099511628211UL;
        }
        return h;
    }

    public void MadeFolder(int pid, string path)
    {
        if (Tool(pid) is not { } tool || !path.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase))
            return;
        lock (gate)
            if (madeInTemp.Count < MaxLinks)
                madeInTemp[path.TrimEnd('\\')] = tool;
    }

    /// <summary>The tool that made this link, if it was seen in the last month.</summary>
    public string? MakerOf(Store store, string link)
    {
        lock (gate)
            return madeInTemp.TryGetValue(link, out var tool) ? tool : store.AiLink(link.ToLowerInvariant());
    }

    // --- The rest ----------------------------------------------------------------------------------

    public void Ran(string tool, string program) => Add(tool, "ran", program, 1);
    public void Raised(string tool, long signal) => Add(tool, "signal", signal.ToString(), 1);

    private void Add(string tool, string kind, string place, long n)
    {
        lock (gate)
        {
            last[tool] = Now();
            other[(tool, kind, place)] = other.GetValueOrDefault((tool, kind, place)) + n;
        }
    }

    public void Talked(int pid, IPAddress with, long bytes, bool sent)
    {
        if (Tool(pid) is not { } tool)
            return;
        lock (gate)
        {
            last[tool] = Now();
            if (talks.Count >= 5000 && !talks.ContainsKey((tool, with)))
                with = IPAddress.None;
            var t = talks.GetValueOrDefault((tool, with));
            talks[(tool, with)] = sent ? (t.Sent + bytes, t.Received) : (t.Sent, t.Received + bytes);
        }
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Whom an address belongs to: the AI service when its name is known, otherwise the owner of the network.</summary>
    internal static (string Name, string Country) Who(IPAddress ip)
    {
        ip = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        if (AiTools.Service(Names.Known(ip.ToString())) is { } s)
            return s;
        return Owners.Of(ip) is { } o ? (o.Name, o.Country) : ("", "");
    }

    /// <summary>
    /// The place a folder is shown under: "p:" a project, "m:" one of your personal folders, "o:" anywhere else.
    /// Asks the disk, so never for each file.
    /// </summary>
    internal static string Place(string dir, Dictionary<string, bool> asked)
    {
        if (Projects.RootOf(dir + @"\x", Array.Empty<string>(), asked) is { } root)
            return "p:" + root;
        foreach (var (personal, _) in People.PersonalRoots)
            if ((dir + "\\").StartsWith(personal, StringComparison.OrdinalIgnoreCase))
            {
                var inside = dir.Length > personal.Length ? dir[personal.Length..].Split('\\')[0] : "";
                return "m:" + (personal + inside).TrimEnd('\\');
            }
        var parts = dir.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return "o:" + (parts.Length < 2 ? dir : parts[0] + "\\" + parts[1]);
    }

    public void Save(Store store, bool now = false, DateTime? today = null)
    {
        lock (gate)
        {
            var date = (today ?? DateTime.Now).Date;
            if (!now && date == day && DateTime.UtcNow - savedAt < TimeSpan.FromMinutes(5))
                return;
            savedAt = DateTime.UtcNow;
            notWritten.Clear();
            var asked = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var rows = files.Select(f => (f.Key.Tool, f.Key.Kind, Place: Place(f.Key.Dir, asked), N: f.Value))
                .Concat(other.Select(o => (o.Key.Tool, o.Key.Kind, o.Key.Place, N: o.Value)));
            foreach (var ((tool, with), (sent, received)) in talks)
            {
                var who = Who(with);
                rows = rows.Append((tool, "sent", who.Name + "|" + who.Country, sent)).Append((tool, "received", who.Name + "|" + who.Country, received));
            }
            // A folder that is a link by now is worth remembering: whoever empties it later deletes at its other end.
            foreach (var (path, tool) in madeInTemp)
                if (IsLink(path))
                    rows = rows.Append((tool, "link", path.ToLowerInvariant(), 1));
            store.AddAi(day, rows.Where(r => r.N > 0).GroupBy(r => (r.Tool, r.Kind, r.Place)).Select(g => (g.Key.Tool, g.Key.Kind, g.Key.Place, g.Sum(r => r.N))).ToList(), last);
            files.Clear();
            other.Clear();
            talks.Clear();
            last.Clear();
            madeInTemp.Clear();
            if (date != day)
                seen.Clear();
            day = date;
        }
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>For the window: every tool of the period, and the programs that may be one.</summary>
    public object View(Store store, int days, Config config)
    {
        Save(store, now: true);
        days = Math.Clamp(days, 1, KeepDays);
        var rows = store.Ai(DateTime.Today.AddDays(1 - days));
        var working = toolOf.Values.ToHashSet();
        return new
        {
            First = store.AiFirst(),
            Tools = rows.Where(r => r.Kind != "service").GroupBy(r => r.Tool).Select(g =>
            {
                var tool = AiTools.ById(g.Key);
                long Sum(string kind) => g.Where(r => r.Kind == kind).Sum(r => r.N);
                var events = g.Where(r => r.Kind == "signal").Select(r => store.SignalById(long.Parse(r.Place))).OfType<Dictionary<string, object?>>()
                    .OrderByDescending(s => s["severity"]).ThenByDescending(s => s["id"]).Take(20).ToList();
                return new
                {
                    tool.Id, tool.Name, tool.Maker, tool.Country, Local = AiTools.IsLocal(tool.Id),
                    Marked = config.AiPrograms.Contains(tool.Id), Now = working.Contains(tool.Id), Last = Sum("last"),
                    Read = Sum("read"), Changed = Sum("changed"), Deleted = Sum("deleted"), Sent = Sum("sent"), Received = Sum("received"),
                    Folders = g.Where(r => r.Kind is "read" or "changed" or "deleted").GroupBy(r => r.Place).Select(f => new
                    {
                        Path = f.Key[2..], Personal = f.Key[0] == 'm',
                        Read = f.Where(r => r.Kind == "read").Sum(r => r.N), Changed = f.Where(r => r.Kind == "changed").Sum(r => r.N), Deleted = f.Where(r => r.Kind == "deleted").Sum(r => r.N),
                    }).OrderByDescending(f => f.Personal).ThenByDescending(f => f.Read + f.Changed + f.Deleted).Take(40),
                    To = g.Where(r => r.Kind == "sent").Select(r => new { Name = r.Place[..r.Place.LastIndexOf('|')], Country = r.Place[(r.Place.LastIndexOf('|') + 1)..], Sent = r.N })
                        .OrderByDescending(t => t.Sent).Take(12),
                    Ran = g.Where(r => r.Kind == "ran").OrderByDescending(r => r.N).Take(12).Select(r => new { Name = r.Place, Times = r.N }),
                    Events = events,
                };
            }).OrderByDescending(t => t.Now).ThenByDescending(t => t.Last),
            Maybe = rows.Where(r => r.Kind == "service").Select(r => (Image: r.Tool, Service: r.Place.Split('|'), r.N))
                .Where(r => MayBeTool(r.Image) && !config.AiNot.Contains(Rules.Stable(r.Image)))
                .GroupBy(r => Rules.Stable(r.Image)).Take(10)
                .Select(g => new { g.First().Image, Name = Path.GetFileName(g.First().Image), Services = g.Select(r => new { Name = r.Service[0], Country = r.Service[1] }).Distinct().Take(4) }),
        };
    }

    /// <summary>A program that could be marked: not a browser, a script host, a part of Windows, Messiah, or one already known.</summary>
    internal static bool MayBeTool(string image) =>
        image.Contains('\\') && !Rules.Browsers.Contains(Path.GetFileName(image)) && !Rules.Interpreters.Contains(Path.GetFileName(image)) &&
        !image.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase) &&
        !Path.GetFileName(image).StartsWith("Messiah.", StringComparison.OrdinalIgnoreCase) &&
        !Path.GetFileName(image).Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase) && AiTools.Of(image, "") == null;
}
