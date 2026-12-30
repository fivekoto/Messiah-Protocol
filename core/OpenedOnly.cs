namespace Messiah.Core;

/// <summary>
/// Opening a file is not reading it: a search that only looks at dates opens every file and takes nothing out.
/// Follows each opened file until it is closed: was anything read from it, or was it mapped into memory? Only a file
/// closed without either is "only opened". Whatever is not known for certain counts as read.
/// All calls come from the event thread.
/// </summary>
internal sealed class OpenedOnly
{
    private const int Max = 20_000;
    private readonly Dictionary<ulong, (Proc P, string Path)> open = new();
    private readonly HashSet<(int Pid, ulong File)> mapped = new();
    // A file can be mapped after its handle is closed.
    private readonly Dictionary<(int Pid, ulong File), (Proc P, string Path)> closed = new();

    public bool Follows(ulong handle) => open.Count > 0 && open.ContainsKey(handle);
    public bool Any => open.Count > 0 || closed.Count > 0;

    public void Opened(ulong handle, Proc p, string path)
    {
        if (open.Count > Max)
            open.Clear();
        open[handle] = (p, path);
        // Until this one is closed it is not known.
        if (p.Contents.TryGetValue(path, out var read) && !read)
            p.Contents.Remove(path);
    }

    /// <summary>The same number was given to another opened file: the end of the first was missed.</summary>
    public void Reused(ulong handle) => open.Remove(handle);

    public void Read(ulong handle)
    {
        if (open.Remove(handle, out var f))
            f.P.Contents[f.Path] = true;
    }

    public void Mapped(int pid, ulong file)
    {
        if (closed.Remove((pid, file), out var f))
            f.P.Contents[f.Path] = true;
        if (open.Count == 0)
            return;
        if (mapped.Count > Max)
        {
            // Forgetting what was mapped must not turn into "only opened".
            mapped.Clear();
            open.Clear();
            return;
        }
        mapped.Add((pid, file));
    }

    public void Closed(ulong handle, ulong file)
    {
        if (!open.Remove(handle, out var f))
            return;
        if (mapped.Contains((f.P.Pid, file)))
            f.P.Contents[f.Path] = true;
        else if (f.P.Contents.TryAdd(f.Path, false))
        {
            if (closed.Count > Max)
                closed.Clear();
            closed[(f.P.Pid, file)] = f;
        }
    }

    public void Clear()
    {
        open.Clear();
        mapped.Clear();
        closed.Clear();
    }
}
