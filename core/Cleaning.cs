namespace Messiah.Core;

/// <summary>Once a day: old records and logs go, so Messiah's data stays small however long it runs.</summary>
internal static class Cleaning
{
    private const int LogDays = 30;

    /// <summary>Returns what went, for the log; null when it is not time.</summary>
    public static (int Signals, int Stories, int Traffic, int Logs)? Tick(Store store, DateTime now)
    {
        var last = DateTime.TryParse(store.GetState("cleaned"), out var t) ? t : (DateTime?)null;
        if (last is { } l && now.Date == l.Date)
            return null;
        store.SetState("cleaned", now.ToString("O"));
        // A clock that jumped far ahead would make everything look old: wait a day and see.
        if (last is not { } before || now < before || now - before > TimeSpan.FromDays(30))
            return null;
        var (signals, stories, traffic) = store.Clean(now);
        return (signals, stories, traffic, Logs(Path.Combine(Paths.DataDir, "logs"), now));
    }

    public static int Logs(string dir, DateTime now)
    {
        var n = 0;
        foreach (var name in new[] { "core-*.log", "update-*.log" })
            foreach (var file in Directory.EnumerateFiles(dir, name))
                try
                {
                    if (now - File.GetLastWriteTime(file) <= TimeSpan.FromDays(LogDays))
                        continue;
                    File.Delete(file);
                    n++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return n;
    }
}
