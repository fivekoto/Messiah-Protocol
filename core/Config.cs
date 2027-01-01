using System.Text.Json;
using System.Text.Json.Serialization;

namespace Messiah.Core;

/// <summary>A folder no program should enter. Kill: stop the process that does.</summary>
internal sealed class GuardFolder
{
    public string Path { get; set; } = "";
    public bool Kill { get; set; } = true;
    public bool Canary { get; set; } = true;

    /// <summary>Programs (full paths) that may enter this folder, because you allowed them.</summary>
    public List<string> Allow { get; set; } = new();

    /// <summary>On pause until then (DateTime.MaxValue: until you resume it). Folder, bait and settings stay.</summary>
    public DateTime? PausedUntil { get; set; }

    /// <summary>Windows lets no program in, except on pause (see FolderLock).</summary>
    public bool Locked { get; set; }

    /// <summary>Who could do what in the folder before it was locked.</summary>
    public string? Rights { get; set; }

    [JsonIgnore]
    public bool Paused => PausedUntil is { } until && until > DateTime.Now;

    public bool Allows(string image) => image.Length > 0 && Allow.Contains(image, StringComparer.OrdinalIgnoreCase);
}

/// <summary>config.json in the data folder. Only administrators can change it.</summary>
internal sealed class Config
{
    /// <summary>Days after install when "new" yellow signals are learned quietly instead of shown.</summary>
    public int LearningDays { get; set; } = 3;

    /// <summary>Count sends to this computer and the home network as possible leaks (for tests only).</summary>
    public bool CountLocal { get; set; }

    public List<GuardFolder> Guards { get; set; } = new();

    /// <summary>Programs that may enter guard folders (file name, e.g. explorer.exe).</summary>
    public List<string> GuardAllow { get; set; } = new() { "explorer.exe", "SearchProtocolHost.exe", "SearchIndexer.exe", "MsMpEng.exe", "OneDrive.exe" };

    public int SweepFiles { get; set; } = 20;
    public int SweepSeconds { get; set; } = 60;
    public int ChangeFiles { get; set; } = 20;
    public int LeakKilobytes { get; set; } = 100;
    /// <summary>From this many personal files read and sent, a leak is red; fewer is yellow. A secret is always red.</summary>
    public int LeakFiles { get; set; } = 3;
    /// <summary>Rules you turned off (their kind, see Catalog). Messiah tells you once when one is turned off.</summary>
    public List<string> RulesOff { get; set; } = new();

    public bool IsOff(string kind) => RulesOff.Contains(kind) && Catalog.Find(kind)?.CanTurnOff != false;

    /// <summary>What pops up on the screen: red, balanced or all (see Notify).</summary>
    public string Notify { get; set; } = "balanced";

    /// <summary>Rules that do not go by it: kind → always or never.</summary>
    public Dictionary<string, string> NotifyRules { get; set; } = new();

    public int WatchSeconds { get; set; } = 10;

    /// <summary>Ask GitHub once a day whether there is a new signed release. Installing always waits for you.</summary>
    public bool UpdateCheck { get; set; } = true;

    /// <summary>Download once a week the public lists that say whose an address is and which names track you (see Owners).</summary>
    public bool AddressLists { get; set; } = true;

    /// <summary>Programs you marked as AI tools, and the suggested ones you said are not (see AiTools, Rules.Stable).</summary>
    public List<string> AiPrograms { get; set; } = new();
    public List<string> AiNot { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public void Save() => File.WriteAllText(Paths.ConfigFile, JsonSerializer.Serialize(this, Json));

    public static Config Load()
    {
        try
        {
            if (File.Exists(Paths.ConfigFile))
            {
                var text = File.ReadAllText(Paths.ConfigFile);
                var loaded = JsonSerializer.Deserialize<Config>(text, Json) ?? new Config();
                // Settings added in a newer version are written in, so the file always shows every option.
                loaded.NotifyRules ??= new();
                loaded.AiPrograms ??= new();
                loaded.AiNot ??= new();
                if (!text.Contains("\"rulesOff\"") || !text.Contains("\"notifyRules\""))
                    try { File.WriteAllText(Paths.ConfigFile, JsonSerializer.Serialize(loaded, Json)); } catch { }
                return loaded;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(T("config.json не се прочете, ползвам настройките по подразбиране: ") + ex.Message);
            return new Config();
        }
        var fresh = new Config();
        try { File.WriteAllText(Paths.ConfigFile, JsonSerializer.Serialize(fresh, Json)); } catch { }
        return fresh;
    }
}
