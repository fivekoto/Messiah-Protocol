using System.Diagnostics;

namespace Messiah.Core;

/// <summary>What you can do from a signal: stop a program, cut its internet (and undo that).</summary>
internal static class Reactions
{
    public static object Kill(int pid, Store store, SignalBus bus)
    {
        var image = Native.ImagePath(pid);
        var name = image.Length > 0 ? Path.GetFileName(image) : "";
        if (image.Length == 0)
            throw new InvalidOperationException(T("Програмата вече не работи."));
        if (Rules.Untouchable.Contains(name) && Trust.Genuine(image) || Rules.IsWindows(image) && !Rules.Interpreters.Contains(name))
            throw new InvalidOperationException(T("Това е част от Windows или Messiah и не се спира оттук."));
        if (!Native.Kill(pid))
            throw new InvalidOperationException(T("Windows не позволи програмата да бъде спряна."));
        store.AddMeasure("kill", image, $"{name} ({pid})");
        bus.Info(T($"Спрян по твое искане: {image} ({pid})"));
        return true;
    }

    public static object Block(string image, Store store, SignalBus bus)
    {
        if (!Path.IsPathFullyQualified(image) || !File.Exists(image))
            throw new InvalidOperationException(T("Не намирам файла на програмата."));
        if (Rules.IsWindows(image) || Rules.Untouchable.Contains(Path.GetFileName(image)) && Trust.Genuine(image))
            throw new InvalidOperationException(T("Интернетът на части от Windows не се спира оттук: това може да спре целия компютър."));
        var active = store.Measures(true).FirstOrDefault(m => (string?)m["kind"] == "block" && string.Equals((string?)m["target"], image, StringComparison.OrdinalIgnoreCase));
        if (active != null)
            return active["id"];
        var id = store.AddMeasure("block", image, Path.GetFileName(image));
        var name = RuleName(id, image);
        foreach (var dir in new[] { "out", "in" })
            Netsh($"advfirewall firewall add rule name=\"{name}\" dir={dir} action=block program=\"{image}\" enable=yes");
        bus.Info(T($"Блокиран интернет: {image}"));
        return id;
    }

    public static object Unblock(long id, Store store, SignalBus bus)
    {
        var m = store.Measures(true).FirstOrDefault(x => (long)x["id"]! == id)
                ?? throw new InvalidOperationException(T("Няма такава активна мярка."));
        if ((string?)m["kind"] == "block")
            Netsh($"advfirewall firewall delete rule name=\"{RuleName(id, (string)m["target"]!)}\"");
        if ((string?)m["kind"] == "nostart")
            NoStart.Revert((string)m["target"]!);
        store.EndMeasure(id);
        bus.Info(T($"Отменена мярка #{id}: {((string?)m["kind"] == "nostart" ? m["detail"] : m["target"])}"));
        return true;
    }

    private static string RuleName(long id, string image) => $"Messiah блок #{id} {Path.GetFileName(image)}";

    private static void Netsh(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("netsh.exe", args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        if (p.ExitCode != 0)
            throw new InvalidOperationException(T("Защитната стена отказа: ") + output.Trim());
    }
}
