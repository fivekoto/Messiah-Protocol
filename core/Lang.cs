using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Messiah;

/// <summary>
/// The two languages. Texts are written in Bulgarian in the code, inside T(...); their English is in Texts.en.txt.
/// T gives one string that holds both, so a signal is stored once and can be read in either language later. Pick
/// takes one language out of it, at the very end: when it is sent to the window, printed or logged.
/// Such strings can be put inside each other and joined like any others.
/// </summary>
internal static class Lang
{
    // Private characters that no text uses: start, middle, end.
    private const char S = '\uE0A1', M = '\uE0A2', E = '\uE0A3';
    private static readonly char[] Marks = { S, M, E };

    /// <summary>The language of Windows: for a window where none was chosen, the log and the command line.</summary>
    public static string OfWindows => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "bg" ? "bg" : "en";
    public static string Default = OfWindows;

    private static readonly Lazy<Dictionary<string, string>> Table = new(Load);
    internal static IReadOnlyDictionary<string, string> English => Table.Value;

    // Values the watchers remember as they are (changing them would look like a change on the computer), and
    // sentences the updater leaves in a file.
    private static readonly (Regex Bg, string En)[] Patterns =
    {
        (new(@"^кабел „(.*)“$", RegexOptions.Singleline), "cable “$1”"),
        (new(@"^Wi-Fi „(.*)“$", RegexOptions.Singleline), "Wi-Fi “$1”"),
        (new(@"^(.*) \(до (\d\d\.\d\d\.\d{4})\)$", RegexOptions.Singleline), "$1 (until $2)"),
        (new(@"^Messiah е обновен до ([\d.]+)\.$"), "Messiah was updated to $1."),
        (new(@"^Обновяването до ([\d.]+) не успя \((.*)\)\. Старата версия е върната\.$", RegexOptions.Singleline), "The update to $1 failed ($2). The old version was put back."),
    };

    private static Dictionary<string, string> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Texts.en.txt");
        if (stream == null)
            return new(); // the guard must run even without its English
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Two lines per text: Bulgarian, then English. {0}, {1}… are the values, \n a new line. # is a comment.</summary>
    internal static Dictionary<string, string> Parse(string file)
    {
        var table = new Dictionary<string, string>();
        string? bg = null;
        foreach (var raw in file.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (bg == null && (line.Length == 0 || line[0] == '#'))
                continue;
            line = line.Replace("\\n", "\n");
            if (bg == null)
                bg = line;
            else
            {
                table.TryAdd(bg, line);
                bg = null;
            }
        }
        return table;
    }

    public static string T(string bg) => Word(bg) is { } en ? Both(bg, en) : bg;
    public static string T(Text text) => text.Result();

    private static string Both(string bg, string en) => bg == en ? bg : $"{S}{bg}{M}{en}{E}";

    private static bool Marked(string s) => s.IndexOfAny(Marks) >= 0;

    /// <summary>The English of a whole fixed text or a remembered value; null when there is none.</summary>
    private static string? Word(string s)
    {
        if (!s.AsSpan().ContainsAnyInRange('\u0400', '\u04FF') || Marked(s))
            return null;
        if (Table.Value.TryGetValue(s, out var en))
            return en;
        foreach (var (bg, to) in Patterns)
            if (bg.IsMatch(s))
                return bg.Replace(s, to);
        return null;
    }

    /// <summary>One language of a text. A text with no English stays as it is.</summary>
    public static string Pick(string s, string lang)
    {
        if (!Marked(s))
            return lang == "en" ? Word(s) ?? s : s;
        if (!WellFormed(s))
            return Strip(s);
        var sb = new StringBuilder(s.Length);
        var at = 0;
        Read(s, ref at, sb, lang == "en");
        return sb.ToString();
    }

    private static void Read(string s, ref int at, StringBuilder? to, bool en)
    {
        while (at < s.Length)
        {
            var c = s[at++];
            if (c == S)
            {
                Read(s, ref at, en ? null : to, en); // up to the middle
                Read(s, ref at, en ? to : null, en); // up to the end
            }
            else if (c is M or E)
                return;
            else
                to?.Append(c);
        }
    }

    private static bool WellFormed(string s)
    {
        var open = new Stack<char>();
        foreach (var c in s)
            switch (c)
            {
                case S: open.Push(M); break;
                case M: if (!open.TryPop(out var m) || m != M) return false; open.Push(E); break;
                case E: if (!open.TryPop(out var e) || e != E) return false; break;
            }
        return open.Count == 0;
    }

    private static string Strip(string s) => string.Concat(s.Split(Marks));

    /// <summary>Does something to each language of a text (cutting it, filling it up to a width).</summary>
    public static string Each(string s, Func<string, string> change) =>
        Marked(s) ? Both(change(Pick(s, "bg")), change(Pick(s, "en"))) : change(s);

    /// <summary>The text between T($"...") quotes: the words are the key of the translation, the values go into both.</summary>
    [InterpolatedStringHandler]
    public sealed class Text
    {
        private readonly StringBuilder key;
        private readonly List<string> values;

        public Text(int literalLength, int formattedCount)
        {
            key = new StringBuilder(literalLength + formattedCount * 3);
            values = new List<string>(formattedCount);
        }

        public void AppendLiteral(string s) => key.Append(s);
        public void AppendFormatted<V>(V value) => AppendFormatted(value, 0, null);
        public void AppendFormatted<V>(V value, string? format) => AppendFormatted(value, 0, format);
        public void AppendFormatted<V>(V value, int alignment) => AppendFormatted(value, alignment, null);

        public void AppendFormatted<V>(V value, int alignment, string? format)
        {
            var s = (value is IFormattable f ? f.ToString(format, null) : value?.ToString()) ?? "";
            // A name from outside (a file, a Wi-Fi network) may not break the text around it.
            if (Marked(s) && !WellFormed(s))
                s = Strip(s);
            s = T(s);
            if (alignment != 0)
                s = Each(s, x => alignment > 0 ? x.PadLeft(alignment) : x.PadRight(-alignment));
            key.Append('{').Append(values.Count).Append('}');
            values.Add(s);
        }

        internal string Result()
        {
            var bg = key.ToString();
            return Both(Fill(bg, "bg"), Fill(Table.Value.GetValueOrDefault(bg, bg), "en"));
        }

        // Each side holds only its own language, so texts inside texts do not grow.
        private string Fill(string words, string lang)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < words.Length; i++)
            {
                var end = words[i] == '{' ? words.IndexOf('}', i) : -1;
                if (end > 0 && int.TryParse(words.AsSpan(i + 1, end - i - 1), out var n) && n < values.Count)
                {
                    sb.Append(Pick(values[n], lang));
                    i = end;
                }
                else
                    sb.Append(words[i]);
            }
            return sb.ToString();
        }
    }

    // --- Sending ------------------------------------------------------------------------------------

    /// <summary>The facts of a signal: a JSON text inside the answer, with its own names and values to translate.</summary>
    internal sealed record Facts(string Json);

    public static void AddTo(JsonSerializerOptions options, string lang)
    {
        options.Converters.Add(new Strings(lang));
        options.Converters.Add(new FactsStrings(lang));
    }

    private sealed class Strings(string lang) : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => r.GetString();
        public override void Write(Utf8JsonWriter w, string value, JsonSerializerOptions o) => w.WriteStringValue(Pick(value, lang));
        public override string ReadAsPropertyName(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => r.GetString()!;
        public override void WriteAsPropertyName(Utf8JsonWriter w, string value, JsonSerializerOptions o) => w.WritePropertyName(Pick(value, lang));
    }

    private sealed class FactsStrings(string lang) : JsonConverter<Facts>
    {
        public override Facts Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => new(r.GetString() ?? "");
        public override void Write(Utf8JsonWriter w, Facts value, JsonSerializerOptions o)
        {
            var text = value.Json;
            try
            {
                var facts = JsonSerializer.Deserialize<Dictionary<string, string?>>(text) ?? new();
                var picked = new Dictionary<string, string?>();
                foreach (var (k, v) in facts)
                    picked[Pick(k, lang)] = v == null ? null : Pick(v, lang);
                text = JsonSerializer.Serialize(picked);
            }
            catch (JsonException) { }
            w.WriteStringValue(text);
        }
    }

    /// <summary>A console that shows one language.</summary>
    internal sealed class OneLanguage(TextWriter to) : TextWriter
    {
        public override Encoding Encoding => to.Encoding;
        public override void Write(char value) => to.Write(value);
        public override void Write(string? value) => to.Write(value == null ? null : Pick(value, Default));
        public override void WriteLine(string? value) => to.WriteLine(value == null ? null : Pick(value, Default));
        public override void WriteLine() => to.WriteLine();
        public override void Flush() => to.Flush();
    }
}
