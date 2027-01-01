using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Messiah;
using Messiah.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

/// <summary>Both languages: every Bulgarian text in the code has its English, and each side gets only its own.</summary>
internal static class Texts
{
    private static readonly Regex Bulgarian = new("[\u0400-\u04FF]");

    // Bulgarian on purpose: file marks, comparisons, names of firewall rules, texts that carry their own English.
    private static readonly string[] Alone =
    {
        "Messiah блок #{0} {1}", "докато те нямаше", "а", "Обясни това.", "лични", "status|антивирусът", "status|защитата в реално време", "status|защитата срещу промени", "{0} (до {1})", "Wi-Fi „", "кабел „", "$1<потребител>",
        "Messiah е обновен до {0}.", "Обновяването до {0} не успя ({1}). Старата версия е върната.",
    };
    // These have their own two-language texts (the installer, the check before a release, the window's frame).
    private static readonly string[] Own = { "Setup.cs", "UiCheck.cs", "Lang.cs", "Uninstall.cs", "MainForm.cs", "PopupWords.cs" };

    public static void Run(Action<string, bool> check, string repo)
    {
        var missing = new List<string>();
        var unwrapped = new List<string>();
        var used = 0;
        foreach (var file in Directory.GetFiles(Path.Combine(repo, "core"), "*.cs").Concat(Directory.GetFiles(Path.Combine(repo, "app"), "*.cs")))
        {
            if (Own.Contains(Path.GetFileName(file)))
                continue;
            foreach (var n in CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot().DescendantNodes())
            {
                if (KeyOf(n) is not { } key || !Bulgarian.IsMatch(key) || Alone.Contains(key) || key.StartsWith("Ти си помощникът") || key.Contains("yesterday|") || key.Contains("|month|") || key.Contains("|week|"))
                    continue;
                used++;
                if (!Lang.English.ContainsKey(key) && Lang.Pick(key, "en") == key)
                    missing.Add($"{Path.GetFileName(file)}: {key}");
                // Values are looked up when they are put into a text; a text with places for values must go through T.
                if (n is InterpolatedStringExpressionSyntax && n.Parent?.Parent?.Parent is not InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "T" or "Say" } or MemberAccessExpressionSyntax { Name.Identifier.Text: "T" } })
                    unwrapped.Add($"{Path.GetFileName(file)}: {key}");
            }
        }
        check($"every one of {used} texts has its English" + string.Concat(missing.Take(10).Select(m => "\n        " + m)), used > 500 && missing.Count == 0);
        check("every text with values goes through T" + string.Concat(unwrapped.Take(10).Select(m => "\n        " + m)), unwrapped.Count == 0);
        check("the English has no Bulgarian letters", Lang.English.Values.All(v => !Bulgarian.IsMatch(v)));
        static string Holes(string s) => string.Join(",", Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Distinct().Order());
        var odd = Lang.English.Where(kv => Holes(kv.Key) != Holes(kv.Value) && kv.Key != "Windows Defender: {0} е изключен{1}").Select(kv => kv.Key).ToList();
        check("the same values in both" + string.Concat(odd.Select(m => "\n        " + m)), odd.Count == 0);

        var inner = Lang.T($"{"app.exe"} отвори {Lang.T("файла-стръв ")}{@"C:\x"}.{""}");
        check("a text inside a text", Lang.Pick(inner, "bg") == @"app.exe отвори файла-стръв C:\x." && Lang.Pick(inner, "en") == @"app.exe opened the bait file C:\x.");
        var cut = Rules.Cut(inner, 12);
        check("cut in both languages", Lang.Pick(cut, "bg") == "app.exe отво…" && Lang.Pick(cut, "en") == "app.exe open…");
        var remembered = "кабел „Дом“";
        check("remembered values", Lang.Pick(Lang.T($"В мрежата {remembered}: {"x"}"), "en") == "On the network cable “Дом”: x" &&
                                  Lang.Pick("Some CA (до 01.02.2030)", "en") == "Some CA (until 01.02.2030)" && Lang.Pick(remembered, "bg") == remembered);
        foreach (var bad in new[] { "\uE0A1x", "x\uE0A3y", "\uE0A2", "a\uE0A1b\uE0A3" })
        {
            var s = Lang.T($"{bad} отвори {"тайна.txt"}.");
            check("a name cannot break the text around it", Lang.Pick(s, "en").EndsWith(" opened тайна.txt.") && Lang.Pick(s, "bg").EndsWith(" отвори тайна.txt."));
        }
        var signal = new Signal { Kind = "x", Severity = Severity.Gray, Title = "", What = "", Why = "", Todo = "", Key = "secret|" + Lang.T("SSH ключове") };
        check("the key of \"this is normal\" does not depend on the language", signal.Key == "secret|SSH ключове");

        foreach (var lang in new[] { "bg", "en" })
        {
            var o = new JsonSerializerOptions();
            Lang.AddTo(o, lang);
            var facts = JsonSerializer.Serialize(new Dictionary<string, string> { ["пуснат от"] = Lang.T("(непознат)"), ["път"] = @"C:\Книги\a.exe" });
            var node = JsonNode.Parse(JsonSerializer.Serialize(new Dictionary<string, object?> { ["what"] = inner, ["n"] = 5, ["list"] = new[] { "Документи" }, ["facts"] = new Lang.Facts(facts) }, o))!;
            var f = JsonNode.Parse(node["facts"]!.GetValue<string>())!;
            check($"answers in one language ({lang})", node["what"]!.GetValue<string>() == Lang.Pick(inner, lang) && node["list"]![0]!.GetValue<string>() == (lang == "en" ? "Documents" : "Документи") &&
                f[lang == "en" ? "started by" : "пуснат от"]!.GetValue<string>() == (lang == "en" ? "(unknown)" : "(непознат)") && f[lang == "en" ? "path" : "път"]!.GetValue<string>() == @"C:\Книги\a.exe");
        }
    }

    private static string? KeyOf(SyntaxNode n)
    {
        if (n is LiteralExpressionSyntax l && l.IsKind(SyntaxKind.StringLiteralExpression))
            return l.Token.ValueText;
        if (n is not InterpolatedStringExpressionSyntax s)
            return null;
        var (key, i) = (new StringBuilder(), 0);
        foreach (var part in s.Contents)
            key.Append(part is InterpolatedStringTextSyntax t ? t.TextToken.ValueText : "{" + i++ + "}");
        return key.ToString();
    }
}
