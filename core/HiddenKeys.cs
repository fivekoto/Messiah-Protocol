using System.Text.RegularExpressions;

namespace Messiah;

/// <summary>
/// Keys and passwords inside a command or a text are blanked before the facts go to an AI or to the clipboard.
/// By their known shapes and by the name in front of them; better one word too many than one key too few.
/// </summary>
internal static class HiddenKeys
{
    private static readonly Regex Shapes = new(
        @"\b(?:sk-[A-Za-z0-9_\-]{12,}|gh[pousr]_[A-Za-z0-9]{16,}|github_pat_[A-Za-z0-9_]{16,}|glpat-[A-Za-z0-9_\-]{12,}|xox[abeoprs]-[A-Za-z0-9\-]{10,}|" +
        @"hf_[A-Za-z0-9]{16,}|npm_[A-Za-z0-9]{20,}|A[KS]IA[0-9A-Z]{16}|AIza[0-9A-Za-z_\-]{30,}|eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]*)", RegexOptions.Compiled);

    private const string Name = @"(?:password|passwd|passphrase|pwd|secret|token|api[-_]?key|access[-_]?key|private[-_]?key|credential|auth)";
    // NAME=value, --name=value, name: value, --name value, Bearer value, https://user:value@host
    private static readonly Regex Named = new(
        @"(?i)((?<![A-Za-z0-9])[\w\-]*" + Name + @"[\w\-]*(?:=|:\s?)(?:bearer\s+|basic\s+)?\\?[""']?|(?<!\S)--?[\w\-]*" + Name + @"[\w\-]*\s+\\?[""']?|\bbearer\s+)([^\s""'\\&,;@<>$%{}\[\]()][^\s""'\\&,;@<>]{3,})",
        RegexOptions.Compiled);

    public static string Blank(string text, string label) =>
        Shapes.Replace(Named.Replace(InAddress.Replace(text, m => m.Groups[1].Value + label), m => Kept(m) ? m.Value : m.Groups[1].Value + label), label);

    private static readonly Regex InAddress = new(@"(://[^/\s:@""]+:)([^\s@/""'\\]{3,})(?=@)", RegexOptions.Compiled);

    // "--token --verbose" is a flag without a value, "max_tokens=1500" a number.
    private static bool Kept(Match m) => m.Groups[2].Value.StartsWith('-') || m.Groups[2].Value.Length < 7 && m.Groups[2].Value.All(char.IsAsciiDigit);
}
