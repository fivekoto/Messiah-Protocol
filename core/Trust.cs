using System.Collections.Concurrent;

namespace Messiah.Core;

/// <summary>
/// Is a program really the one its file name says? Anyone can call a file OneDrive.exe or explorer.exe, so an
/// exemption by name counts only when the file lies where only administrators can write, or carries the signature
/// of the company that makes the program.
/// </summary>
internal static class Trust
{
    private static HashSet<string> Set(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

    /// <summary>Parts of Windows: only from Windows' own folders.</summary>
    private static readonly HashSet<string> WindowsNames = Set(
        "explorer.exe", "SearchProtocolHost.exe", "SearchIndexer.exe", "SearchFilterHost.exe", "SearchHost.exe",
        "MsMpEng.exe", "MpDefenderCoreService.exe", "NisSrv.exe", "dllhost.exe", "StartMenuExperienceHost.exe",
        "backgroundTaskHost.exe", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe",
        "svchost.exe", "userinit.exe", "conhost.exe", "sihost.exe", "dwm.exe", "fontdrvhost.exe",
        "WindowsTerminal.exe", "OpenConsole.exe");

    /// <summary>Programs with a known maker: the signature must be theirs, wherever the file is.</summary>
    private static readonly Dictionary<string, string> Makers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OneDrive.exe"] = "Microsoft", ["msedge.exe"] = "Microsoft", ["Dropbox.exe"] = "Dropbox",
        ["GoogleDriveFS.exe"] = "Google", ["chrome.exe"] = "Google", ["brave.exe"] = "Brave",
        ["firefox.exe"] = "Mozilla", ["vivaldi.exe"] = "Vivaldi", ["opera.exe"] = "Opera",
    };

    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    // Folders inside Windows where ordinary programs can write.
    private static readonly string[] OpenInWindows =
        { @"Temp\", @"Tasks\", @"tracing\", @"System32\Tasks\", @"SysWOW64\Tasks\", @"System32\spool\drivers\color\", @"System32\Microsoft\Crypto\RSA\MachineKeys\" };

    private static readonly string[] ProgramFolders =
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath).Where(p => p.Length > 0).Select(p => p + "\\").Distinct().ToArray();

    private static readonly string Defender =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender\");

    private static readonly ConcurrentDictionary<string, (DateTime Written, string? Signer)> signers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For the tests: another way to ask who signed a file.</summary>
    internal static Func<string, string?> SignerOf = Native.Signer;

    private static bool Under(string image, string folder) => image.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    private static bool InWindows(string image) =>
        Under(image, Windows) && !OpenInWindows.Any(o => Under(image, Windows + o));

    public static bool Genuine(string image)
    {
        if (!image.Contains('\\') || image.Contains(@"\..\"))
            return false;
        var name = Path.GetFileName(image);
        if (WindowsNames.Contains(name))
            return InWindows(image) || Under(image, Defender) ||
                   ProgramFolders.Any(p => Under(image, p + @"WindowsApps\") || Under(image, p + @"Windows Defender\"));
        if (name.Equals("Messiah.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("Messiah.Core.exe", StringComparison.OrdinalIgnoreCase))
            return Under(image, ProgramFolders[0] + @"Messiah\") || image.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        if (Makers.TryGetValue(name, out var maker))
            return Signer(image)?.StartsWith(maker, StringComparison.OrdinalIgnoreCase) == true;
        return InWindows(image) || ProgramFolders.Any(p => Under(image, p)) || Signer(image) != null;
    }

    /// <summary>A name Messiah knows the right place or maker of (others in your own lists are taken as you wrote them).</summary>
    public static bool Knows(string name) => WindowsNames.Contains(name) || Makers.ContainsKey(name);

    /// <summary>Kept per file until the file changes. Offline: no network.</summary>
    internal static string? Signer(string image)
    {
        try
        {
            var written = File.GetLastWriteTimeUtc(image);
            if (signers.TryGetValue(image, out var known) && known.Written == written)
                return known.Signer;
            var signer = SignerOf(image);
            if (signers.Count > 2000)
                signers.Clear();
            signers[image] = (written, signer);
            return signer;
        }
        catch { return null; }
    }
}
