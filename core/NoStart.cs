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

    internal sealed record Undo(string Kind, string Where, string Name, string? Before);

    public static object Do(long signalId, Store store, SignalBus bus)
    {
        var s = store.SignalById(signalId) ?? throw new InvalidOperationException(T("Няма такъв сигнал."));
        if (s["kind"] as string != "autorun" || s["key"] is not string key || !key.StartsWith("autorun|"))
            throw new InvalidOperationException(T("Това не е запис за старт с Windows."));
        return DoEntry(key["autorun|".Length..], store, bus);
    }

    /// <summary>
    /// The same from the Windows page: an entry as the page names it (run|&lt;hive&gt;\&lt;path&gt;|&lt;name&gt;,
    /// startup|&lt;file&gt;, task|&lt;name&gt;, service|&lt;name&gt;; anything after is ignored).
    /// </summary>
    public static object DoEntry(string entry, Store store, SignalBus bus)
    {
        var plan = Plan(entry) ?? throw new InvalidOperationException(T("Този запис не може да се изключи, без да се изтрие. Премахни го ръчно, ако не ти трябва."));
        if (MeasureFor(store, plan.Label) != null)
            throw new InvalidOperationException(T("Вече е изключен."));
        var undo = Apply(plan.Undo, on: false);
        var id = store.AddMeasure("nostart", JsonSerializer.Serialize(undo), plan.Label);
        bus.Info(T($"Изключен {plan.Label} (мярка #{id})."));
        return id;
    }

    /// <summary>The measure that keeps this label off, if there is one: what "turn it back on" undoes.</summary>
    public static long? MeasureFor(Store store, string label) =>
        store.Measures(true).Where(m => (string?)m["kind"] == "nostart" && (string?)m["detail"] == label).Select(m => (long?)m["id"]).FirstOrDefault();

    /// <summary>What turning this entry off would do, and its name for the measures list; null if it cannot be turned off.</summary>
    public static (Undo Undo, string Label)? Plan(string entry)
    {
        var parts = entry.Split('|');
        var kind = parts[0];
        if (parts.Length < 2 || parts[1].Length == 0)
            return null;
        switch (kind)
        {
            case "run" when parts.Length > 2 && parts[1].EndsWith(@"\Run", StringComparison.OrdinalIgnoreCase) && !parts[1].Contains(@"\Policies\",StringComparison.OrdinalIgnoreCase):
                if (IsOwn(parts[2]))
                    return null;
                return (new Undo("approved", parts[1][..parts[1].IndexOf('\\')] + "|Run", parts[2], null), T($"старт на „{parts[2]}“"));
            case "startup":
            {
                var file = parts[1];
                if (IsOwn(Path.GetFileNameWithoutExtension(file)))
                    return null;
                var person = People.Profiles.FirstOrDefault(p => file.StartsWith(p.Home + "\\", StringComparison.OrdinalIgnoreCase));
                return (new Undo("approved", (person?.Sid ?? "HKLM") + "|StartupFolder", Path.GetFileName(file), null),
                        T($"старт на „{Path.GetFileName(file)}“ от папката Startup"));
            }
            case "task":
                // Windows' own tasks stay as they are: turning them off breaks updates and maintenance.
                if (parts[1].StartsWith(@"Microsoft\Windows\", StringComparison.OrdinalIgnoreCase) || IsOwn(parts[1]))
                    return null;
                return (new Undo("task", "", "\\" + parts[1], null), T($"планирана задача „{parts[1]}“"));
            case "service":
                if (IsOwn(parts[1]))
                    return null;
                return (new Undo("service", "", parts[1], null), T($"услуга „{parts[1]}“"));
            default:
                return null;
        }
    }

    private static bool IsOwn(string name) => name.Contains("Messiah", StringComparison.OrdinalIgnoreCase);

    public static void Revert(string target)
    {
        var undo = JsonSerializer.Deserialize<Undo>(target) ?? throw new InvalidOperationException(T("Мярката не може да се прочете."));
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
                    throw new InvalidOperationException(T("Профилът на този човек не е зареден (не е влязъл в Windows)."));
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
                Run("schtasks.exe", $"/Change /TN \"{u.Name}\" /{(on ? "ENABLE" : "DISABLE")}");
                return u;
            case "service":
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + u.Name, writable: true)
                                ?? throw new InvalidOperationException(T("Услугата я няма."));
                if (on)
                {
                    key.SetValue("Start", int.Parse(u.Before ?? "3"), RegistryValueKind.DWord);
                    return u;
                }
                var image = key.GetValue("ImagePath") as string ?? "";
                if (Rules.IsWindows(ExeOf(image)) || u.Name.Equals("Messiah", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(T("Това е услуга на Windows или на Messiah и не се изключва оттук."));
                var before = key.GetValue("Start") is int st ? st : 3;
                key.SetValue("Start", 4, RegistryValueKind.DWord);
                return u with { Before = before.ToString() };
            }
            default:
                throw new InvalidOperationException(T("Непозната мярка."));
        }
    }

    /// <summary>
    /// The program in a command line: "C:\x\y.exe" -k a, or C:\x y\z.exe -k a without quotes. Drivers and
    /// libraries count too: \??\C:\Program Files\x\y.sys has spaces and no quotes, and must not end at "C:\Program".
    /// </summary>
    internal static string ExeOf(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
            return command[1..].Split('"')[0];
        var m = ProgramFile.Match(command);
        return m.Success ? m.Groups[1].Value : command.Split(' ')[0];
    }

    private static readonly System.Text.RegularExpressions.Regex ProgramFile = new(
        @"^(.*?\.(?:exe|sys|dll|com|scr|bat|cmd))(?=$|[\s,""])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static void Run(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        if (p.ExitCode != 0)
            throw new InvalidOperationException(T("Windows отказа: ") + err.Trim());
    }
}
