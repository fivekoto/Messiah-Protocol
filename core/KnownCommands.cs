using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// Hidden PowerShell commands that were read by a person and only ask Windows something. Compared as a whole: one
/// changed word and it is unknown again. Guessing from a few words what a text does would let malware look harmless.
/// </summary>
internal static class KnownCommands
{
    public const string ReadsSignature = "signature";

    /// <summary>SHA-256 of the text, with the spaces and the name of the environment variable evened out.</summary>
    internal static readonly Dictionary<string, string> Texts = new()
    {
        // An editor's updater asks who signed the new version before it installs it. Read on 1 January 2027.
        ["642F24A6A3B47591F1FCA67A094F264238FB5E13B1AFC2C41C0E5AE146896BAE"] = ReadsSignature,
    };

    // Windows' own PowerShell, without a profile, and nothing else on the line that could bring in other code.
    private static readonly Regex Plain = new(
        @"^(?:""[^""]+""|\S+)(?:\s+-(?:NoLogo|NonInteractive|ExecutionPolicy\s+\w+|WindowStyle\s+\w+|NoProfile))*\s+-EncodedCommand\s+[A-Za-z0-9+/=]+\s*$", RegexOptions.IgnoreCase);

    public static string? Of(string image, string commandLine, string hidden)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return new[] { "System32", "SysWOW64" }.Any(d => image.Equals($@"{windows}\{d}\WindowsPowerShell\v1.0\powershell.exe", StringComparison.OrdinalIgnoreCase)) &&
               Plain.IsMatch(commandLine) && commandLine.Contains(" -NoProfile ", StringComparison.OrdinalIgnoreCase)
            ? Texts.GetValueOrDefault(Print(hidden)) : null;
    }

    internal static string Print(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        Regex.Replace(Regex.Replace(text, @"\$env:\w+", "$$env:X"), @"\s+", " ").Trim())));
}
