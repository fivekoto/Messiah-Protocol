using System.Text.Json;
using System.Text.Json.Serialization;

namespace Messiah.Core;

/// <summary>
/// How a signal came to be, step by step, so the window can show it again. Built when the signal is raised, from what
/// the guard still remembers at that moment; stored and forgotten together with the signal. Only what the signal
/// itself may tell: folders, a few file names and addresses, never contents.
/// </summary>
internal sealed class Replay
{
    /// <summary>One moment: Who did What (a place or an address), N files or Bytes. Until: when a group of equal ones ended.</summary>
    internal sealed record Step(DateTime At, string Do, string Who, string? What = null, int N = 0, long Bytes = 0, string? File = null, bool Secret = false, DateTime? Until = null);

    internal sealed record Link(string Name, string Image, DateTime Start);
    internal sealed record Goal(string Name, long Bytes);

    /// <summary>Who started whom, the oldest first; the last is the one the signal names.</summary>
    public List<Link> Chain { get; init; } = new();
    public List<Step> Steps { get; init; } = new();
    public List<Goal> To { get; init; } = new();
    /// <summary>When the signal was raised.</summary>
    public DateTime Told { get; init; } = DateTime.Now;

    private const int MaxSteps = 60;
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public string Write() => JsonSerializer.Serialize(this, Json);
    public static Replay? Read(string? text)
    {
        try { return text == null ? null : JsonSerializer.Deserialize<Replay>(text, Json); }
        catch (JsonException) { return null; } // a damaged record: the signal is still there
    }

    public static Replay Of(Proc p, IEnumerable<Step> steps, IEnumerable<Goal>? to = null)
    {
        var chain = new List<Link>();
        for (var a = p; a != null && chain.Count < 5; a = a.Parent)
            chain.Add(new Link(a.Name, a.Image, a.Start));
        chain.Reverse();
        return new Replay { Chain = chain, Steps = Few(steps.OrderBy(s => s.At).ToList()), To = to?.ToList() ?? new() };
    }

    public static Step Open(string path, Proc.Opened how) =>
        new(how.At, "open", how.By, how.Secret ?? People.Short(Path.GetDirectoryName(path) ?? path), 1, File: Path.GetFileName(path), Secret: how.Secret != null);

    public static Step Gone(DateTime at, string who, string path) =>
        new(at, "delete", who, People.Short(Path.GetDirectoryName(path) ?? path), 1, File: Path.GetFileName(path));

    /// <summary>Equal steps close to one another become one, more and more of them until few enough are left.</summary>
    internal static List<Step> Few(List<Step> all)
    {
        if (all.Count < 2)
            return all;
        for (var close = TimeSpan.FromSeconds(1); ; close *= 2)
        {
            var few = new List<Step>();
            var open = new Dictionary<(string, string, string?, bool), int>();
            foreach (var s in all)
            {
                var key = (s.Do, s.Who, s.What, s.Secret);
                if (open.TryGetValue(key, out var i) && s.At - few[i].At < close)
                    few[i] = few[i] with { N = few[i].N + s.N, Bytes = few[i].Bytes + s.Bytes, Until = s.Until ?? s.At };
                else
                {
                    open[key] = few.Count;
                    few.Add(s);
                }
            }
            if (few.Count <= MaxSteps)
                return few;
            // Many different places in one moment: the largest tell the story.
            if (close > TimeSpan.FromDays(400))
                return few.OrderByDescending(s => s.Secret).ThenByDescending(s => s.N).Take(MaxSteps).OrderBy(s => s.At).ToList();
        }
    }
}

/// <summary>When a process sent and how much, in at most 64 pieces: the longer it goes on, the coarser they get.</summary>
internal sealed class Sends
{
    private const int Max = 64;
    private readonly List<(DateTime At, long Bytes)> parts = new();
    private TimeSpan piece = TimeSpan.FromSeconds(1);

    public IReadOnlyList<(DateTime At, long Bytes)> Parts => parts;

    public void Add(DateTime at, long bytes)
    {
        if (parts.Count > 0 && at - parts[^1].At < piece)
        {
            parts[^1] = (parts[^1].At, parts[^1].Bytes + bytes);
            return;
        }
        if (parts.Count == Max)
        {
            for (var i = 0; i < Max / 2; i++)
                parts[i] = (parts[2 * i].At, parts[2 * i].Bytes + parts[2 * i + 1].Bytes);
            parts.RemoveRange(Max / 2, Max / 2);
            piece *= 2;
        }
        parts.Add((at, bytes));
    }
}
