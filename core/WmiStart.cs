using System.Management;

namespace Messiah.Core;

/// <summary>
/// Commands Windows runs by itself when something happens (WMI event consumers). Few honest programs use them, and
/// they are in none of the usual lists of what starts with Windows, so malware likes them.
/// </summary>
internal static class WmiStart
{
    private static Dictionary<string, string> last = new();
    private static long lookedAt = -1;

    /// <summary>Name → what it runs. Asked at most once a minute; when it cannot be read, the last answer stays.</summary>
    public static Dictionary<string, string> Look()
    {
        if (lookedAt >= 0 && Environment.TickCount64 - lookedAt < 60_000)
            return last;
        lookedAt = Environment.TickCount64;
        try
        {
            var found = new Dictionary<string, string>();
            foreach (var kind in new[] { "CommandLineEventConsumer", "ActiveScriptEventConsumer" })
            {
                using var search = new ManagementObjectSearcher(@"root\subscription", "SELECT * FROM " + kind);
                using var all = search.Get();
                foreach (ManagementObject o in all)
                    using (o)
                        found[o["Name"] as string ?? "?"] = kind[0] == 'C'
                            ? Command(o["ExecutablePath"] as string, o["CommandLineTemplate"] as string)
                            : Script(o["ScriptingEngine"] as string, o["ScriptFileName"] as string, o["ScriptText"] as string);
            }
            last = found;
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return last;
    }

    internal static string Command(string? program, string? line) =>
        string.IsNullOrWhiteSpace(line) ? program ?? "" : string.IsNullOrWhiteSpace(program) || line.Contains(program, StringComparison.OrdinalIgnoreCase) ? line : program + " " + line;

    internal static string Script(string? engine, string? file, string? text) =>
        (engine ?? "script") + ": " + (string.IsNullOrWhiteSpace(file) ? text?.Trim() ?? "" : file);
}
