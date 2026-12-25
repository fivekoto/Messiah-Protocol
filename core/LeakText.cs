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

    /// <summary>What one program did: how many of the files it opened and how much it sent itself.</summary>
    internal sealed record Part(string Name, int Opened, long Sent);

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

    /// <summary>First the ones that opened files, then the ones that sent the most.</summary>
    public static List<Part> Who(IEnumerable<(string Path, string By)> opened, IReadOnlyDictionary<string, long> sent)
    {
        var files = opened.GroupBy(o => o.By, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(o => o.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(), StringComparer.OrdinalIgnoreCase);
        return files.Keys.Union(sent.Keys, StringComparer.OrdinalIgnoreCase)
            .Select(n => new Part(n, files.GetValueOrDefault(n), sent.GetValueOrDefault(n)))
            .OrderBy(w => w.Opened == 0).ThenByDescending(w => w.Sent).ToList();
    }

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

    public static string What(string name, string chain, IReadOnlyList<Item> files, long sent, IReadOnlyList<string> to,
        IReadOnlyList<Part> who, string? ai, IReadOnlyCollection<string>? carried = null, bool served = false, string? called = null, long above = 0)
    {
        var kb = Rules.Kb(sent);
        // The program named is the one that started it all; the ones it started may have done the work.
        var others = who.Any(w => !w.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        called ??= name;
        var text = new StringBuilder(carried is { Count: > 0 }
            ? files.Count > 1
                ? T($"{called} изпрати {kb} в интернет, след като получи съдържание от {files.Count} твои файла през друга програма.")
                : T($"{called} изпрати {kb} в интернет, след като получи съдържание от твой файл през друга програма.")
            : others
            ? files.Count > 1
                ? T($"{called} и програмите, пуснати от него, отвориха {files.Count} твои файла и след това изпратиха {kb} в интернет.")
                : T($"{called} и програмите, пуснати от него, отвориха твой файл и след това изпратиха {kb} в интернет.")
            : files.Count > 1
            ? T($"{called} отвори {files.Count} твои файла и след това изпрати {kb} в интернет.")
            : T($"{called} отвори твой файл и след това изпрати {kb} в интернет."));
        if (ai != null)
            text.Append(T($" Пуснат е от ИИ инструмента {ai}."));
        if (above > 0)
            text.Append(T($" Програмите, които са го пуснали, изпратиха още {Rules.Kb(above)} след това."));
        if (others)
        {
            text.Append(T("\n\nКой какво направи:"));
            foreach (var w in who.Take(Shown))
                text.Append("\n• ").Append(w.Name).Append(" – ").Append(
                    w.Opened == 0 ? T($"изпрати {Rules.Kb(w.Sent)}, не е отварял от тези файлове")
                    : w.Sent == 0 ? T($"отвори файлове: {w.Opened}, не е изпратил нищо след това")
                    : T($"отвори файлове: {w.Opened}, изпрати {Rules.Kb(w.Sent)}"));
            if (who.Count > Shown)
                text.Append(T($"\n• и още {who.Count - Shown}"));
        }
        if (carried is { Count: > 0 })
        {
            text.Append(T("\n\nКак са стигнали до него:"));
            foreach (var way in carried.Take(Shown))
                text.Append("\n• ").Append(way);
        }
        if (served)
            text.Append(T("\n\nДруги компютри сами са се свързали с програмата и са взели данните. Така работят P2P програмите и сървърите."));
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
        if (chain != called)
            text.Append(T("\n\nКой го е пуснал: ")).Append(chain);
        return text.ToString();
    }
}
