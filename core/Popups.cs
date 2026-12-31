namespace Messiah;

/// <summary>Used by the window: which notification to show next, and which signals wait to be shown together.</summary>
internal sealed class Popups
{
    internal sealed record Item(long Id, long Severity, string When, string Title, string What, string Kind = "", string Process = "", string Image = "");

    /// <summary>Top: the one it opens. Count: how many it stands for.</summary>
    internal sealed record Popup(Item Top, int Count);

    private const long Hour = 3_600_000, AfterOther = 60_000;
    private readonly List<Item> waiting = new();
    private long? together, last;

    /// <summary>You opened the window or chose something else: what waited is not news any more.</summary>
    public void Clear() => waiting.Clear();

    /// <summary>Called every few seconds with the signals that are new since the last time.</summary>
    public Popup? Next(IEnumerable<Item> fresh, long now)
    {
        var all = fresh.ToList();
        waiting.AddRange(all.Where(i => i.When == "later"));
        var urgent = all.Where(i => i.When == "now").ToList();
        if (urgent.Count > 0)
        {
            last = now;
            return Of(urgent);
        }
        // Not right over a more important one.
        if (waiting.Count == 0 || now - together < Hour || now - last < AfterOther)
            return null;
        together = now;
        var popup = Of(waiting);
        waiting.Clear();
        return popup;
    }

    private static Popup Of(List<Item> items) => new(items.OrderByDescending(i => i.Severity).ThenByDescending(i => i.Id).First(), items.Count);
}
