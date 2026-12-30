using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// What a program that runs scripts (python.exe, powershell.exe, node.exe) is running. "This is normal" for
/// python.exe must mean this script, not every script there will ever be. The answer is the command up to and
/// including the script file (its own arguments change from run to run), or a mark of the whole command when the
/// code is in the command itself. When in doubt it is the whole command: rather one signal more.
/// </summary>
internal static class ScriptId
{
    public const string Sep = " › ";
    private static readonly Regex Versioned = new(@"^python[\d.]+w?\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool Runs(string name) => Rules.Interpreters.Contains(name) || Versioned.IsMatch(name);

    /// <summary>For a key: the program, and for one that runs scripts also which script.</summary>
    public static string Key(string image, string commandLine, int pid, DateTime start)
    {
        var program = image.ToLowerInvariant();
        var name = Path.GetFileName(image);
        if (!Runs(name))
            return program;
        // A command that could not be read says nothing about the next one: only this very process.
        var id = commandLine.Trim().Length == 0 ? $"? {pid} {start.Ticks}" : Of(name, commandLine);
        return program + Sep + id.Replace('|', '¦');
    }

    internal static string Of(string name, string commandLine)
    {
        var args = Split(commandLine).Skip(1).ToList();
        if (args.Count == 0)
            return "-";
        var end = name.ToLowerInvariant() switch
        {
            "py.exe" => Python(args),
            "node.exe" => Node(args),
            "deno.exe" or "bun.exe" => args.Count > 1 && args[0] == "run" ? 1 + Node(args.Skip(1).ToList()) : Node(args),
            "powershell.exe" or "pwsh.exe" => PowerShell(args),
            "wscript.exe" or "cscript.exe" => args.FindIndex(a => !a.StartsWith("//")) + 1,
            var n when n.StartsWith("python") => Python(args),
            _ => 0,
        };
        // 0: no script file found, or a program (cmd, bash, rundll32) where the whole command is what it does.
        return end > 0
            ? Rules.Stable(string.Join(' ', args.Take(end)))
            : "#" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', args))))[..16].ToLowerInvariant();
    }

    /// <summary>The script or module that Python or Node was given, as written in the command; null when there is none.</summary>
    internal static (string Name, bool Module)? Script(string name, string commandLine)
    {
        var args = Split(commandLine).Skip(1).ToList();
        var end = IsPython(name) ? Python(args) : name.Equals("node.exe", StringComparison.OrdinalIgnoreCase) ? Node(args) : 0;
        return end > 0 ? (args[end - 1], IsPython(name) && end > 1 && args[end - 2] == "-m") : null;
    }

    internal static bool IsPython(string name) => name.StartsWith("python", StringComparison.OrdinalIgnoreCase) && Runs(name) || name.Equals("py.exe", StringComparison.OrdinalIgnoreCase);

    // Each returns how many arguments lead up to and include the script; 0 when there is none.

    private static int Python(List<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == "-m")
                return i + 1 < args.Count ? i + 2 : 0;
            if (a is "-W" or "-X" or "--check-hash-based-pycs")
                i++;
            else if (a == "-" || (a.StartsWith('-') && !a.StartsWith("--") && a.Contains('c')))
                return 0; // code in the command, or typed in
            else if (!a.StartsWith('-'))
                return i + 1;
        }
        return 0;
    }

    private static readonly HashSet<string> NodeValue = new()
        { "-r", "--require", "--import", "--loader", "--experimental-loader", "-C", "--conditions", "--env-file", "--config", "-c", "--import-map", "--preload" };

    private static int Node(List<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (NodeValue.Contains(a))
                i++;
            else if (a is "-" or "-e" or "-p" or "-pe" or "eval" || a.StartsWith("--eval") || a.StartsWith("--print"))
                return 0;
            else if (!a.StartsWith('-'))
                return i + 1;
        }
        return 0;
    }

    private static int PowerShell(List<string> args)
    {
        for (var i = 0; i + 1 < args.Count; i++)
            if (args[i].Length > 1 && args[i][0] is '-' or '/' && args[i].Length > 1 &&
                "file".StartsWith(args[i][1..], StringComparison.OrdinalIgnoreCase))
                return i + 2;
            else if (args[i].Length > 1 && args[i][0] is '-' or '/' && args[i].Length > 1 && args[i][1] is 'c' or 'C' or 'e' or 'E' &&
                     !args[i][1..].StartsWith("ex", StringComparison.OrdinalIgnoreCase))
                return 0; // -Command, -EncodedCommand: whatever follows is code
        return 0;
    }

    /// <summary>The words of a command line, with quotes taken away.</summary>
    internal static List<string> Split(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\' && i + 1 < line.Length && line[i + 1] == '"')
            {
                word.Append('"');
                i++;
                any = true;
            }
            else if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                    words.Add(word.ToString());
                word.Clear();
                any = false;
            }
            else
            {
                word.Append(c);
                any = true;
            }
        }
        if (any)
            words.Add(word.ToString());
        return words;
    }
}
