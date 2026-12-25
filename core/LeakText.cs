using System.Text;

namespace Messiah.Core;

/// <summary>
/// The words of a "sent data out" signal: what was opened, how much went out and where, and what can be said from
/// the sizes. It never says that nothing leaked: a part of any file may have gone, and more may be sent later.
/// </summary>
internal static class LeakText
{
    /// <summary>Size is null when it is not known (deleted, not allowed, on another computer).</summary>
    internal sealed record Item(string Path, string? Secret, long? Size);

    private const int Shown = 5;
    private const int Measured = 500; // looking at sizes must stay quick: it happens while events wait

    // Already packed inside, so they cannot go out much smaller than they are. Anything else may be packed first.
    private static readonly HashSet<string> Packed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".webm", ".mp3", ".m4a", ".flac", ".ogg", ".jpg", ".jpeg", ".png", ".gif", ".webp",
        ".heic", ".zip", ".7z", ".rar", ".gz", ".docx", ".xlsx", ".pptx",
    };

    public static List<Item> Measure(IEnumerable<KeyValuePair<string, string?>> files) =>
        files.OrderBy(f => f.Value == null).Select((f, i) => new Item(f.Key, f.Value, i < Measured ? SizeOf(f.Key) : null)).ToList();

    private static long? SizeOf(string path)
    {
        if (path.StartsWith(@"\\"))
            return null; // another computer: could take seconds
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch { return null; }
    }

    /// <summary>Could the whole file be inside this many bytes? Unknown counts as yes.</summary>
    public static bool Fits(Item file, long sent) =>
        file.Size is not { } size || size <= (Packed.Contains(Path.GetExtension(file.Path)) ? sent : sent * 20);

    public static string What(string name, string chain, IReadOnlyList<Item> files, long sent, IReadOnlyList<string> to, string? ai)
    {
        var kb = Rules.Kb(sent);
        var text = new StringBuilder(files.Count > 1
            ? T($"{name} отвори {files.Count} твои файла и след това изпрати {kb} в интернет.")
            : T($"{name} отвори твой файл и след това изпрати {kb} в интернет."));
        if (ai != null)
            text.Append(T($" Пуснат е от ИИ инструмента {ai}."));
        var secrets = files.Where(f => f.Secret != null).Select(f => f.Secret!).Distinct().ToList();
        if (secrets.Count > 0)
            text.Append(T("\n\nВнимание, сред тях има: ")).Append(string.Join(", ", secrets)).Append('.');

        var fit = files.Where(f => Fits(f, sent)).ToList();
        if (files.Count > 0)
        {
            text.Append("\n\n").Append(
                fit.Count == 0 ? T($"Изпратеното до този момент ({kb}) е твърде малко, за да побере цял някой от файловете. Може да е пратена част от файл.")
                : fit.Count == files.Count ? T("По размер всеки от тези файлове може да е изпратен цял.")
                : T($"По размер {fit.Count} от файловете може да са изпратени цели. Останалите {files.Count - fit.Count} са твърде големи, за да са пратени цели до този момент."));
            text.Append(fit.Count > 0 && fit.Count < files.Count ? T("\n\nФайлове (първо тези, които се побират):") : T("\n\nФайлове:"));
            foreach (var f in files.OrderBy(f => f.Secret == null).ThenBy(f => !Fits(f, sent)).Take(Shown))
                text.Append("\n• ").Append(People.Short(f.Path)).Append(" – ")
                    .Append(f.Size is { } size ? Rules.Kb(Math.Max(1024, size)) : T("неизвестен размер"));
            if (files.Count > Shown)
                text.Append(T($"\n• и още {files.Count - Shown}"));
        }
        text.Append(T("\n\nИзпратено най-много към:"));
        foreach (var where in to)
            text.Append("\n• ").Append(where);
        if (chain != name)
            text.Append(T("\n\nКой го е пуснал: ")).Append(chain);
        return text.ToString();
    }
}
