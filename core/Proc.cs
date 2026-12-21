using System.Text;

namespace Messiah.Core;

/// <summary>What one process did. Kept for a while after it exits, so short scripts are not lost.</summary>
internal sealed class Proc
{
    public int Pid;
    public int ParentPid;
    public string Image = "";
    public string CommandLine = "";
    public DateTime Start;
    public DateTime? End;
    public Proc? Parent;
    public readonly List<Proc> Children = new();

    /// <summary>The nearest AI tool among itself and its ancestors, if any.</summary>
    public Proc? Ai;

    public readonly HashSet<string> Personal = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Secrets = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Created = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folders where it just renamed a file it made itself (a download: name.tmp → name.txt), and when.</summary>
    public readonly Dictionary<string, DateTime> OwnRenamed = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Changed = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Deleted = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, long> SentTo = new();
    public readonly Queue<DateTime> RecentPersonal = new();
    public readonly Queue<DateTime> RecentChanges = new();

    /// <summary>Totals for this process and everything it started (kept up to date as events arrive).</summary>
    public int TreeRead;
    public long TreeSent;

    public bool SweepRaised, ChangeRaised;
    /// <summary>The strongest leak signal already raised for this incident (yellow can still grow into red).</summary>
    public Severity? LeakRaised;
    public readonly HashSet<string> SecretRaised = new();
    public bool Killed;
    /// <summary>Which of Windows' own activities this is ("" for none, null until worked out).</summary>
    public string? Activity;
    public readonly HashSet<string> GuardRaised = new(StringComparer.OrdinalIgnoreCase);

    // A server: connections it accepted (remote ip:port) and what it sent back on them, which is an answer, not a leak.
    public readonly Dictionary<string, DateTime> Inbound = new();
    public readonly Dictionary<string, DateTime> InboundFrom = new();
    public DateTime LastInbound;
    public long Served;
    // Files asked of it from outside that look like secrets (a scan): their paths, and which of them exist.
    public readonly List<string> Probes = new();
    public readonly List<string> ProbesFound = new();
    public DateTime ProbeAt;
    public Severity? ProbeRaised;

    /// <summary>Accepted a connection from the internet in the last two minutes.</summary>
    public bool Serving => DateTime.Now - LastInbound < TimeSpan.FromMinutes(2);

    public string Name => Image.Length > 0 ? Path.GetFileName(Image) : (Pid == 4 ? "System" : "?");
    public string KeyImage => Image.ToLowerInvariant();
    public bool Acted => Personal.Count + Secrets.Count + Changed.Count + Deleted.Count + SentTo.Count + Probes.Count > 0;

    /// <summary>Ancestors up to (not including) the processes at the top of everyone's tree.</summary>
    public IEnumerable<Proc> SelfAndAncestors()
    {
        var depth = 0;
        for (var cur = this; cur != null && depth < 12; cur = cur.Parent, depth++)
        {
            if (depth > 0 && Rules.Roots.Contains(cur.Name))
                yield break;
            yield return cur;
        }
    }

    public IEnumerable<Proc> Tree()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var t in c.Tree())
                yield return t;
    }

    public string Chain()
    {
        var names = new List<string>();
        for (var cur = this; cur != null && names.Count < 5; cur = cur.Parent)
            names.Add(cur.Name);
        names.Reverse();
        return string.Join(" → ", names);
    }

    public Dictionary<string, string> Facts() => new()
    {
        ["процес"] = $"{Name} ({Pid})",
        ["път"] = Image,
        ["команда"] = Rules.Cut(CommandLine, 400),
        ["пуснат от"] = Parent?.Chain() ?? "(непознат)",
        ["ИИ инструмент"] = Ai?.Name ?? "",
    };

    public string Story(string why)
    {
        var tree = Tree().ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"── История: {Name} ({Pid}) {why} ──");
        sb.AppendLine($"   Пуснат от: {Parent?.Chain() ?? "(непознат)"}");
        if (Ai != null && Ai != this) sb.AppendLine($"   ИИ:        пуснат (пряко или не) от {Ai.Name}");
        if (CommandLine.Length > 0) sb.AppendLine($"   Команда:   {Rules.Cut(CommandLine, 300)}");
        sb.AppendLine($"   Живя:      {((End ?? DateTime.Now) - Start).TotalSeconds:0.0} s");
        if (tree.Count > 1) sb.AppendLine($"   Пусна:     {string.Join(", ", tree.Skip(1).Select(t => t.Name).Distinct())}");
        Summ(sb, "Лични файлове", tree.SelectMany(t => t.Personal));
        Summ(sb, "Тайни", tree.SelectMany(t => t.Secrets.Keys));
        Summ(sb, "Промени", tree.SelectMany(t => t.Changed));
        Summ(sb, "Изтри", tree.SelectMany(t => t.Deleted));
        var sent = tree.SelectMany(t => t.SentTo).GroupBy(kv => kv.Key)
            .Select(g => (Where: g.Key, Bytes: g.Sum(kv => kv.Value))).OrderByDescending(x => x.Bytes).ToList();
        if (sent.Count > 0)
            sb.AppendLine($"   Изпрати:   {Rules.Kb(sent.Sum(x => x.Bytes))} към {string.Join("; ", sent.Take(4).Select(x => $"{Names.Label(x.Where)}, {Rules.Kb(x.Bytes)}"))}");
        var served = tree.Sum(t => t.Served);
        if (served > 0)
            sb.AppendLine($"   Отговори:  {Rules.Kb(served)} на връзки отвън от {tree.SelectMany(t => t.InboundFrom.Keys).Distinct().Count()} адреса");
        return sb.ToString().TrimEnd();
    }

    public static string Folders(IEnumerable<string> paths, int top = 3) =>
        string.Join(", ", paths.GroupBy(x => People.Short(Path.GetDirectoryName(x) ?? x), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Take(top).Select(g => $"{g.Key} ({g.Count()})"));

    private static void Summ(StringBuilder sb, string label, IEnumerable<string> paths)
    {
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count > 0)
            sb.AppendLine($"   {label + ":",-14} {list.Count} · {Folders(list)}");
    }
}
