using System.Net;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// The signals of one AI job belong together: a tool that builds and tests for an hour raises dozens of the same few.
/// This only says which signals are of one job and which of them are worth a look; the window puts the rest in one row.
/// Nothing is hidden, no colour changes and no tool is exempt. Worth a look is whatever is not routine for that tool:
/// a serious kind, or the first time it does this, in this folder, or sends to this place.
/// </summary>
internal sealed class Jobs(Store store)
{
    /// <summary>Only these can become routine. Any other kind is always worth a look.</summary>
    private static readonly HashSet<string> Routine = new() { "hidden", "replaced", "new-program", "first-net", "secret", "leak", "sweep" };

    private static readonly Regex Changing = new(@"[0-9a-f]{6,}|\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Sent = new(@"^• (?:(\S+) \()?(\d+\.\d+\.\d+\.\d+|\[[0-9a-f:]+\]):\d+", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);

    // What each tool has done before, and in which signal it was first.
    private readonly Dictionary<string, long> first = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();
    private long upTo;
    private bool owners;

    public List<Dictionary<string, object?>> Mark(List<Dictionary<string, object?>> signals)
    {
        lock (gate)
        {
            if (owners != Owners.Ready)
                (owners, upTo) = (Owners.Ready, 0); // bare addresses have another name now
            if (upTo == 0)
                first.Clear();
            foreach (var old in store.SignalsOfKinds(Routine, upTo))
            {
                upTo = Math.Max(upTo, (long)old["id"]!);
                if (Know.Fact(old, "ИИ инструмент") is { Length: > 0 } tool)
                    foreach (var deed in Deeds(old))
                        first.TryAdd(tool + "|" + deed, (long)old["id"]!);
            }
            foreach (var s in signals)
            {
                if ((long)s["learned"]! == 1 || Know.Fact(s, "ИИ инструмент") is not { Length: > 0 } tool)
                    continue;
                var project = Know.Fact(s, "работи в");
                s["job"] = new { Key = tool.ToLowerInvariant() + "|" + project.ToLowerInvariant(), Name = AiTools.Of(tool, "")?.Name ?? tool, Project = Path.GetFileName(project) };
                s["look"] = (long)s["severity"]! == 0 ? null : !Routine.Contains((string)s["kind"]!) ? "kind"
                    : Deeds(s).Any(d => first.GetValueOrDefault(tool + "|" + d, long.MaxValue) >= (long)s["id"]!) ? "first" : null;
                if (s["look"] != null && s.ContainsKey("title"))
                    s["same"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Same(s))))[..16];
            }
        }
        return signals;
    }

    /// <summary>What waits for you: different things worth a look, and apart from them how many are the usual of an AI tool.</summary>
    /// <param name="All">Every signal not looked at, one by one.</param>
    /// <param name="Top">The newest of each thing, the red first.</param>
    /// <param name="By">The same by program, as Store.WaitingBy gives them.</param>
    internal sealed record Left(long Red, long Yellow, long Usual, long All, List<Dictionary<string, object?>> Top, List<Dictionary<string, object?>> By, Dictionary<long, long[]> Same);

    private Left? left;
    private (long, long, bool) leftAt;

    public Left Waiting()
    {
        lock (gate)
        {
            var (count, sum) = store.Unseen();
            if (left != null && leftAt == (count, sum, Owners.Ready))
                return left;
            var rows = Mark(store.Waiting(5000));
            var things = rows.Where(r => !r.ContainsKey("job") || r["look"] != null).GroupBy(Same).Select(g => g.OrderByDescending(r => (long)r["id"]!).ToList())
                .OrderByDescending(g => (long)g[0]["severity"]!).ThenByDescending(g => (long)g[0]["id"]!).ToList();
            long Of(long severity) => things.Count(g => (long)g[0]["severity"]! == severity);
            var same = new Dictionary<long, long[]>();
            foreach (var g in things.Where(g => g.Count > 1))
                foreach (var r in g)
                    same[(long)r["id"]!] = g.Select(x => (long)x["id"]!).Where(id => id <= (long)r["id"]!).ToArray();
            leftAt = (count, sum, Owners.Ready);
            return left = new Left(Of(2), Of(1), rows.Count - things.Sum(g => g.Count), count, things.Take(3).Select(g => g[0]).ToList(),
                things.Select(g => g[0]).Where(r => r["image"] is string { Length: > 0 }).ToList(), same);
        }
    }

    /// <summary>A signal you opened, and with it the earlier ones that say the same.</summary>
    public void Seen(long id)
    {
        if (Waiting().Same.TryGetValue(id, out var all))
            store.AckAll(all);
        else
            store.Ack(id);
    }

    // Said again in the same words by the same program it is one thing. Where the words name files, commands or places,
    // other ones are another thing; of these the words alone say enough.
    private static readonly HashSet<string> ByTitle = new() { "memory", "mass-change", "replaced", "new-program", "first-net" };

    internal static string Same(Dictionary<string, object?> s)
    {
        var kind = (string)s["kind"]!;
        var more = ByTitle.Contains(kind) ? "" : kind == "leak" ? string.Join("|", Deeds(s).Distinct().Order(StringComparer.Ordinal)) : Changing.Replace(s["what"] as string ?? "", "#");
        return string.Join("|", kind, s["severity"], s["title"], Rules.Stable(s["image"] as string ?? ""), more);
    }

    /// <summary>What was done, without what changes every time (numbers, temporary folders, the program in the middle).</summary>
    internal static IEnumerable<string> Deeds(Dictionary<string, object?> signal)
    {
        var kind = (string)signal["kind"]!;
        var parts = (signal["key"] as string ?? "").Split('|');
        switch (kind)
        {
            case "hidden":
                yield return kind;
                break;
            case "secret":
                yield return $"{kind}|{parts[^1]}|{(InTemp(Lang.Pick(signal["what"] as string ?? "", "bg")) ? "temp" : "")}";
                break;
            case "leak":
                foreach (var file in parts.Skip(4))
                    yield return $"{kind}|{(file.StartsWith('#') ? "many" : InTemp(file) ? "temp" : Path.GetDirectoryName(file) ?? file)}";
                if (parts.Length < 5)
                    yield return kind; // from before 2.0.13: no folders in it
                var what = Lang.Pick(signal["what"] as string ?? "", "bg");
                var to = what.IndexOf("\n\nИзпратено най-много към:", StringComparison.Ordinal);
                if (to >= 0)
                    foreach (Match m in Sent.Matches(what[to..]))
                        yield return "to|" + Place(m.Groups[1].Value, m.Groups[2].Value.Trim('[', ']'));
                break;
            case "sweep":
                yield return $"{kind}|{parts[^1]}";
                break;
            default: // a program by its file
                var program = parts.ElementAtOrDefault(1) ?? "";
                yield return $"{kind}|{(InTemp(program) ? "temp|" + Path.GetFileName(program) : Changing.Replace(program, "#"))}";
                break;
        }
    }

    private static bool InTemp(string text) => text.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase) || text.Contains(@"\Windows\Temp\", StringComparison.OrdinalIgnoreCase);

    /// <summary>A service by its name without the part in front; a bare address by whose it is, or by its network.</summary>
    private static string Place(string name, string address)
    {
        if (name.Length > 0)
            return string.Join('.', name.Split('.').TakeLast(name.Split('.') is [.., var second, { Length: 2 }] && second.Length <= 3 ? 3 : 2));
        if (!IPAddress.TryParse(address, out var ip))
            return address;
        return Owners.Of(ip)?.Name is { Length: > 0 } owner ? owner : string.Join('.', address.Split('.', ':').Take(2));
    }
}
