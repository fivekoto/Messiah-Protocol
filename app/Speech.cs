using System.Text.Json.Nodes;

namespace Messiah.App;

/// <summary>The language of the window: the one chosen in Settings, or Windows' own if none was chosen.</summary>
internal static class Speech
{
    public static readonly string SettingsFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Messiah", "window.json");

    private static string? chosen;

    public static string Language
    {
        get => chosen ??= Saved() ?? Lang.OfWindows;
        set => chosen = value == "en" ? "en" : "bg";
    }

    private static string? Saved()
    {
        try { return JsonNode.Parse(File.ReadAllText(SettingsFile))?["lang"]?.GetValue<string>() is { } l ? l == "bg" ? "bg" : "en" : null; }
        catch { return null; }
    }

    /// <summary>A text written in Bulgarian (its English is in core\Texts.en.txt), in the window's language.</summary>
    public static string Say(string text) => Lang.Pick(Lang.T(text), Language);
    public static string Say(Lang.Text text) => Lang.Pick(Lang.T(text), Language);
}
