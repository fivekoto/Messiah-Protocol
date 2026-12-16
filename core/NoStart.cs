using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace Messiah.Core;

/// <summary>
/// "Do not start": turns off a start-up entry from its signal without deleting it, the way Windows' own start-up
/// list does, and can turn it back on. Run keys and the Startup folder: the "approved" mark next to them.
/// Scheduled tasks: disabled. Services: set not to start (the old setting is kept for undo).
/// </summary>
internal static class NoStart
{
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private sealed record Undo(string Kind, string Where, string Name, string? Before);

    public static object Do(long signalId, Store store, SignalBus bus)
    {
        var s = store.SignalById(signalId) ?? throw new InvalidOperationException("Няма такъв сигнал.");
        if (s["kind"] as string != "autorun" || s["key"] is not string key)
            throw new InvalidOperationException("Това не е запис за старт с Windows.");
        var parts = key.Split('|');
        // autorun|run|<hive>\<path>|<value name>|<command>, autorun|startup|<file>|…, autorun|task|<file>|…, autorun|service|<name>|…
        var kind = parts.Length > 2 ? parts[1] : "";
        Undo undo;
        string label;
        switch (kind)
        {
            case "run" when parts.Length > 3 && parts[2].EndsWith(@"\Run", StringComparison.OrdinalIgnoreCase) && !parts[2].Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase):
            {
                var hive = parts[2][..parts[2].IndexOf('\\')];
                undo = new Undo("approved", hive + "|Run", parts[3], null);
                label = $"старт на „{parts[3]}“";
                break;
            }
            case "startup" when parts.Length > 2:
            {
                var file = parts[2];
                var person = People.Profiles.FirstOrDefault(p => file.StartsWith(p.Home + "\\", StringComparison.OrdinalIgnoreCase));
                undo = new Undo("approved", (person?.Sid ?? "HKLM") + "|StartupFolder", Path.GetFileName(file), null);
                label = $"старт на „{Path.GetFileName(file)}“ от папката Startup";
                break;
            }
            case "task" when parts.Length > 2:
                undo = new Undo("task", "", "\\" + parts[2], null);
                label = $"планирана задача „{parts[2]}“";
                break;
            case "service" when parts.Length > 2:
                undo = new Undo("service", "", parts[2], null);
                label = $"услуга „{parts[2]}“";
                break;
            default:
                throw new InvalidOperationException("Този запис не може да се изключи, без да се изтрие. Премахни го ръчно, ако не ти трябва.");
        }
        if (store.Measures(true).Any(m => (string?)m["kind"] == "nostart" && (string?)m["detail"] == label))
            throw new InvalidOperationException("Вече е изключен.");
        undo = Apply(undo, on: false);
        var id = store.AddMeasure("nostart", JsonSerializer.Serialize(undo), label);
        bus.Info($"Изключен {label} (мярка #{id}).");
        return id;
    }

    public static void Revert(string target)
    {
        var undo = JsonSerializer.Deserialize<Undo>(target) ?? throw new InvalidOperationException("Мярката не може да се прочете.");
        Apply(undo, on: true);
    }

    /// <summary>Turns the entry off or back on; returns what is needed to undo it.</summary>
    private static Undo Apply(Undo u, bool on)
    {
        switch (u.Kind)
        {
            case "approved":
            {
                var (hive, list) = (u.Where[..u.Where.IndexOf('|')], u.Where[(u.Where.IndexOf('|') + 1)..]);
                using var root = hive == "HKLM" ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64) : Registry.Users.OpenSubKey(hive, writable: true);
                if (root == null)
                    throw new InvalidOperationException("Профилът на този човек не е зареден (не е влязъл в Windows).");
                // A 64-bit and a 32-bit list exist for the machine; the entry may be in either, so both are marked.
                var lists = hive == "HKLM" && list == "Run" ? new[] { "Run", "Run32" } : new[] { list };
                string? before = null;
                foreach (var l in lists)
                {
                    using var key = root.CreateSubKey(Approved + l, writable: true);
                    if (on)
                    {
                        if (u.Before == null) key.DeleteValue(u.Name, throwOnMissingValue: false);
                        else key.SetValue(u.Name, Convert.FromBase64String(u.Before), RegistryValueKind.Binary);
                    }
                    else
                    {
                        before ??= key.GetValue(u.Name) is byte[] b ? Convert.ToBase64String(b) : null;
                        var value = new byte[12];
                        value[0] = 3; // off, as Windows writes it: 3, then the time it was turned off
                        BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(value, 4);
                        key.SetValue(u.Name, value, RegistryValueKind.Binary);
                    }
                }
                return u with { Before = before };
            }
            case "task":
                AutorunWatcher.Expect("task|" + u.Name.TrimStart('\\'));
                Run("schtasks.exe", $"/Change /TN \"{u.Name}\" /{(on ? "ENABLE" : "DISABLE")}");
                return u;
            case "service":
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + u.Name, writable: true)
                                ?? throw new InvalidOperationException("Услугата я няма.");
                if (on)
                {
                    key.SetValue("Start", int.Parse(u.Before ?? "3"), RegistryValueKind.DWord);
                    return u;
                }
                var image = key.GetValue("ImagePath") as string ?? "";
                if (Rules.IsWindows(ExeOf(image)) || u.Name.Equals("Messiah", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Това е услуга на Windows или на Messiah и не се изключва оттук.");
                var before = key.GetValue("Start") is int st ? st : 3;
                key.SetValue("Start", 4, RegistryValueKind.DWord);
                return u with { Before = before.ToString() };
            }
            default:
                throw new InvalidOperationException("Непозната мярка.");
        }
    }

    /// <summary>The program in a service command line: "C:\x\y.exe" -k a, or C:\x\y.exe -k a.</summary>
    private static string ExeOf(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
            return command[1..].Split('"')[0];
        var end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return end > 0 ? command[..(end + 4)] : command.Split(' ')[0];
    }

    private static void Run(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        if (p.ExitCode != 0)
            throw new InvalidOperationException("Windows отказа: " + err.Trim());
    }
}
