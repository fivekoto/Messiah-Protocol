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
            }
        }
        return signals;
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
