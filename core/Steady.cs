namespace Messiah.Core;

/// <summary>
/// Work that must not bring the guard down. When Windows has no memory left, almost any call can fail, also those that
/// never do otherwise. An error on a thread of its own ends the whole program, so everything that runs by itself goes
/// through here: the error is written once, and the work is tried again later.
/// </summary>
internal static class Steady
{
    private static readonly object gate = new();
    private static readonly Dictionary<string, DateTime> said = new();

    /// <summary>Does it and says whether it went well. Never throws, also when the error cannot even be written.</summary>
    public static bool Try(string name, Action work, Action<string>? say)
    {
        try
        {
            work();
            return true;
        }
        catch (Exception ex)
        {
            try
            {
                // The same trouble every few seconds would fill the log: once in ten minutes is enough.
                var key = name + "|" + ex.GetType().Name;
                lock (gate)
                {
                    if (said.TryGetValue(key, out var at) && DateTime.Now - at < TimeSpan.FromMinutes(10))
                        return false;
                    if (said.Count > 200)
                        said.Clear();
                    said[key] = DateTime.Now;
                }
                say?.Invoke(T($"Не стана този път ({name}): {ex.Message} Messiah опитва пак."));
            }
            catch { }
            return false;
        }
    }

    /// <summary>A thread that cannot end the guard. Windows may refuse even a new thread: then it is tried again until it starts.</summary>
    public static Thread? Start(string name, Action work, CancellationToken stop, Action<string>? say, ThreadPriority priority = ThreadPriority.Normal)
    {
        while (!stop.IsCancellationRequested)
        {
            Thread? made = null;
            if (Try(name, () => { NeedRoom(); made = new Thread(() => { Try(name, HoldStack, null); Try(name, work, say); }) { IsBackground = true, Name = name, Priority = priority }; made.Start(); }, say))
                return made;
            stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(3));
        }
        return null;
    }

    /// <summary>Before a new thread: with no memory at all it would end the program, so better not begin.</summary>
    internal static void NeedRoom()
    {
        if (Memory.NoneNow)
            throw new OutOfMemoryException();
    }

    /// <summary>
    /// Windows gives a thread its stack page by page. When a page is refused, the program ends at once and no "catch" helps.
    /// So the part that is really used (a quarter of a megabyte) is taken at the start, while there is some.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static void HoldStack()
    {
        Span<byte> part = stackalloc byte[256 * 1024];
        for (var i = part.Length - 1; i >= 0; i -= 4096)
            Volatile.Write(ref part[i], 1);
    }

    /// <summary>
    /// With no memory at all .NET itself can end the program, at a place no "catch" reaches: when it needs room to prepare a
    /// piece of code. So work that can wait, waits. Asking Windows how much there is needs no memory.
    /// </summary>
    internal static void Rest(CancellationToken stop)
    {
        while (Memory.NoneNow && !stop.IsCancellationRequested)
            Thread.Sleep(500);
    }

    /// <summary>Again and again until told to stop, with a pause in between, whatever happens inside.</summary>
    public static void Loop(string name, TimeSpan pause, Action work, CancellationToken stop, Action<string>? say)
    {
        while (!stop.IsCancellationRequested)
        {
            Rest(stop);
            Try(name, work, say);
            stop.WaitHandle.WaitOne(pause);
        }
    }
}
