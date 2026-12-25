using System.Collections.Concurrent;
using System.Diagnostics;

namespace Messiah.Core;

/// <summary>
/// Words that tell apart different programs whose file has the same name. The name a program gives itself is used
/// only when its signature is valid: anyone can write any name into a file. Otherwise its folder tells it apart.
/// </summary>
internal static class Labels
{
    private static readonly ConcurrentDictionary<string, (DateTime Written, string? Name)> known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For the tests: another way to ask what a file calls itself.</summary>
    internal static Func<string, string?> DescriptionOf = path => FileVersionInfo.GetVersionInfo(path).FileDescription;

    /// <summary>Program file → its label, only for those that share a file name with another one here.</summary>
    public static Dictionary<string, string> Apart(IEnumerable<string> images)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var same in images.Where(i => i.Contains('\\')).Distinct(StringComparer.OrdinalIgnoreCase)
                     .GroupBy(i => Path.GetFileName(i), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var own = same.ToDictionary(i => i, OwnName, StringComparer.OrdinalIgnoreCase);
            foreach (var image in same)
                labels[image] = own[image] is { } name && own.Values.Count(o => name.Equals(o, StringComparison.OrdinalIgnoreCase)) == 1
                    ? name
                    : $"{same.Key} · {FolderOf(image, same)}";
        }
        return labels;
    }

    /// <summary>What to call one program: its own name when signed, otherwise its file.</summary>
    public static string Of(string image) => OwnName(image) ?? Path.GetFileName(image);

    /// <summary>The nearest folder in which it differs from the others.</summary>
    private static string FolderOf(string image, IEnumerable<string> same)
    {
        var mine = image.Split('\\');
        var others = same.Where(o => !o.Equals(image, StringComparison.OrdinalIgnoreCase)).Select(o => o.Split('\\')).ToList();
        for (var back = 2; back <= mine.Length; back++)
            if (others.All(o => o.Length < back || !o[^back].Equals(mine[^back], StringComparison.OrdinalIgnoreCase)))
                return mine[^back];
        return Path.GetDirectoryName(image) ?? image;
    }

    private static string? OwnName(string image)
    {
        try
        {
            var written = File.GetLastWriteTimeUtc(image);
            if (known.TryGetValue(image, out var before) && before.Written == written)
                return before.Name;
            string? name = null;
            if (Trust.Signer(image) != null)
            {
                name = new string((DescriptionOf(image) ?? "").Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
                name = name.Length is 0 or > 60 ? null : name;
            }
            if (known.Count > 2000)
                known.Clear();
            known[image] = (written, name);
            return name;
        }
        catch { return null; }
    }
}
