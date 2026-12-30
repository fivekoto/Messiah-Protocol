using System.Text.RegularExpressions;

namespace Messiah.Core;

/// <summary>
/// AI tools and AI services from everywhere, known by name. The country is where the maker is; empty when it is not
/// clear. It is only shown: the rules are the same for all of them. What is missing here you can mark yourself, and a
/// program that talks to a known service is suggested.
/// </summary>
internal static class AiTools
{
    internal sealed record Tool(string Id, string Name, string Maker, string Country);

    // Words: anywhere in the file name or a folder, or in the command of a script host, but only as a whole word
    // ("ngrok" is not Grok). Files: names too common for that, so only this exact file. Commands: only for script hosts.
    private sealed record Entry(Tool Tool, string? Words, string[] Files, string? Commands);

    private static Entry E(string id, string name, string maker, string country, string? words, string files = "", string? commands = null) =>
        new(new Tool(id, name, maker, country), words, files.Split(' ', StringSplitOptions.RemoveEmptyEntries), commands);

    // The first that fits wins: the narrower ones stand first.
    private static readonly Entry[] All =
    {
        // America
        E("claude-code", "Claude Code", "Anthropic", "US", @"claude-code|\.local\\bin\\claude"),
        E("claude", "Claude", "Anthropic", "US", "claude|anthropic"),
        E("codex", "Codex", "OpenAI", "US", "codex"),
        E("chatgpt", "ChatGPT", "OpenAI", "US", "chatgpt|openai"),
        E("gemini", "Gemini", "Google", "US", "gemini|gemini-cli"),
        E("antigravity", "Antigravity", "Google", "US", "antigravity"),
        E("copilot", "Copilot", "Microsoft", "US", "copilot|m365copilot|mscopilot"),
        E("cursor", "Cursor", "Anysphere", "US", "cursor|cursor-agent"),
        E("devin", "Devin", "Cognition", "US", null, "devin.exe"),
        E("windsurf", "Windsurf", "Cognition", "US", "windsurf|codeium"),
        E("grok", "Grok", "xAI", "US", "grok|grok-cli|grok-code"),
        E("kiro", "Kiro", "Amazon", "US", "kiro|kiro-cli|amazon-q"),
        E("amp", "Amp", "Amp", "US", null, "", "@sourcegraph/amp|@ampcode"),
        E("goose", "Goose", "Block", "US", "block-goose|goose-cli", "goose.exe goosed.exe"),
        E("warp", "Warp", "Warp", "US", null, "warp.exe"),
        E("droid", "Droid", "Factory", "US", "factory-cli|factory-desktop", "droid.exe"),
        E("augment", "Augment", "Augment Code", "US", "augmentcode|auggie"),
        E("perplexity", "Perplexity", "Perplexity", "US", "perplexity"),
        E("poe", "Poe", "Quora", "US", null, "poe.exe"),
        E("aider", "Aider", "", "", "aider|aider-chat"),
        E("cline", "Cline", "Cline", "US", "cline"),
        E("roo", "Roo Code", "Roo Code", "US", "roo-code|roo-cline"),
        E("kilo", "Kilo Code", "Kilo", "US", "kilocode|kilo-code|@kilocode"),
        E("continue", "Continue", "Continue", "US", @"continue\.dev|@continuedev"),
        E("opencode", "OpenCode", "", "", "opencode|opencode-ai"),
        E("openclaw", "OpenClaw", "", "", "openclaw|clawdbot|moltbot"),
        E("openhands", "OpenHands", "", "", "openhands"),
        E("pi", "Pi", "", "", null, "", "pi-coding-agent"),
        E("crush", "Crush", "Charm", "US", null, "crush.exe", "@charmland/crush"),
        E("open-interpreter", "Open Interpreter", "", "", "open-interpreter"),
        E("zed", "Zed", "Zed Industries", "US", null, "zed.exe"),
        E("cohere", "Cohere", "Cohere", "CA", "cohere"),
        // Europe and Israel
        E("mistral", "Mistral Vibe", "Mistral AI", "FR", "mistral|mistral-vibe|mistralai|le-chat"),
        E("junie", "Junie", "JetBrains", "CZ", "junie"),
        E("alephalpha", "Aleph Alpha", "Aleph Alpha", "DE", "aleph-alpha|aleph_alpha"),
        E("flux", "FLUX", "Black Forest Labs", "DE", "black-forest-labs"),
        E("lumo", "Lumo", "Proton", "CH", "proton-lumo|proton lumo", "lumo.exe"),
        E("lovable", "Lovable", "Lovable", "SE", "lovable"),
        E("stability", "Stable Diffusion", "Stability AI", "GB", "stable-diffusion|stable-diffusion-webui|stability-ai|stabilitymatrix"),
        E("tabnine", "Tabnine", "Tabnine", "IL", "tabnine"),
        E("qodo", "Qodo", "Qodo", "IL", "qodo|codiumai|@qodo"),
        E("ai21", "AI21", "AI21 Labs", "IL", "ai21"),
        // China
        E("deepseek", "DeepSeek", "DeepSeek", "CN", "deepseek|deepseek-cli"),
        E("qwen-code", "Qwen Code", "Alibaba", "CN", "qwen-code"),
        E("qwen", "Qwen", "Alibaba", "CN", "qwen|qianwen|tongyi"),
        E("qoder", "Qoder", "Alibaba", "CN", "qoder|qoderwork|lingma"),
        E("kimi", "Kimi", "Moonshot AI", "CN", "kimi|kimi-cli|kimi-code|moonshot|moonshotai"),
        E("zcode", "ZCode", "Z.ai", "CN", "zcode"),
        E("glm", "GLM", "Z.ai", "CN", "chatglm|codegeex|autoglm|autoclaw|zhipu|zhipuai"),
        E("trae", "Trae", "ByteDance", "CN", "trae|trae-cn|marscode"),
        E("doubao", "Doubao", "ByteDance", "CN", "doubao|coze"),
        E("codebuddy", "CodeBuddy", "Tencent", "CN", "codebuddy|workbuddy|codebuddy-code"),
        E("yuanbao", "Yuanbao", "Tencent", "CN", "yuanbao|hunyuan"),
        E("comate", "Comate", "Baidu", "CN", "comate"),
        E("wenxin", "Wenxin", "Baidu", "CN", "wenxin|wenxiaoyan|qianfan"),
        E("spark", "SparkDesk", "iFlytek", "CN", "sparkdesk|iflycode"),
        E("minimax", "MiniMax", "MiniMax", "CN", "minimax|minimax-agent|hailuo"),
        E("stepfun", "StepFun", "StepFun", "CN", "stepfun"),
        E("sense", "SenseNova", "SenseTime", "CN", "sensenova|sensechat"),
        E("skywork", "Skywork", "Kunlun", "CN", "skywork"),
        E("cherry", "Cherry Studio", "", "CN", "cherry studio|cherry-studio|cherrystudio"),
        E("manus", "Manus", "Manus", "", null, "manus.exe"),
        // Japan
        E("sakana", "Sakana", "Sakana AI", "JP", "sakana|sakana-code|sakanaai"),
        E("plamo", "PLaMo", "Preferred Networks", "JP", "plamo|pfnet"),
        E("elyza", "ELYZA", "ELYZA", "JP", "elyza"),
        E("tsuzumi", "tsuzumi", "NTT", "JP", "tsuzumi"),
        E("rinna", "rinna", "rinna", "JP", null, "", "rinna"),
        E("rakuten", "Rakuten AI", "Rakuten", "JP", "rakutenai|rakuten-ai|rakuten ai"),
        E("cotomi", "cotomi", "NEC", "JP", null, "cotomi.exe", "nec-cotomi"),
        // Korea and India
        E("upstage", "Upstage", "Upstage", "KR", null, "", "upstage"),
        E("clova", "CLOVA", "Naver", "KR", "hyperclova|hyperclovax|clovastudio"),
        E("sarvam", "Sarvam", "Sarvam AI", "IN", "sarvam|sarvamai"),
        // Models on your own computer, and what is built on any model
        E("ollama", "Ollama", "Ollama", "US", "ollama"),
        E("lmstudio", "LM Studio", "Element Labs", "US", @"lmstudio|lm[\s-]?studio|lms"),
        E("jan", "Jan", "", "", @"jan\.ai", "jan.exe"),
        E("gpt4all", "GPT4All", "Nomic AI", "US", "gpt4all"),
        E("llama", "llama.cpp", "", "", "llama|llamafile|vllm"),
        E("kobold", "KoboldCpp", "", "", "kobold|koboldcpp|koboldai"),
        E("openwebui", "Open WebUI", "", "", @"open[\s-]?webui"),
        E("anythingllm", "AnythingLLM", "", "", "anythingllm"),
        E("comfyui", "ComfyUI", "", "", "comfyui|comfy"),
        E("pinokio", "Pinokio", "", "", "pinokio"),
        E("textgen", "Text generation web UI", "", "", "text-generation|text-generation-webui"),
        E("sillytavern", "SillyTavern", "", "", "sillytavern"),
        E("msty", "Msty", "", "", "msty"),
        E("lobehub", "LobeHub", "", "", "lobehub|lobechat|lobe-chat"),
        E("chatbox", "Chatbox", "", "", null, "chatbox.exe"),
        E("frameworks", "AI agent", "", "", "crewai|autogen|langchain|langgraph"),
    };

    // Before 2.0.13 these were looked for anywhere, also inside a longer word, and must not be missed now.
    private static readonly string[] Loose =
    {
        "claude", "anthropic", "cursor", "windsurf", "copilot", "codex", "openai", "chatgpt", "gemini", "ollama", "lmstudio", "aider",
        "cline", "tabnine", "codeium", "kobold", "pinokio", "comfyui", "anythingllm", "gpt4all", "text-generation", "sillytavern",
        "open-interpreter", "crewai", "autogen", "langchain", "llama",
    };

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex Any = new(string.Join('|', All.SelectMany(e => new[] { e.Words, e.Commands }).OfType<string>().Concat(Loose)), Options);
    private static readonly Dictionary<string, Regex> Words = All.Where(e => e.Words != null).ToDictionary(e => e.Tool.Id, e => Whole(e.Words!));
    private static readonly Dictionary<string, Regex> Commands = All.Where(e => e.Commands != null).ToDictionary(e => e.Tool.Id, e => Whole(e.Commands!));
    private static Regex Whole(string words) => new($@"(?<![a-z0-9])(?:{words})(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A person can be called Claude or Devin: the name of their folder says nothing about the program in it.
    private static readonly Regex Person = new(@"([\\/]users[\\/])[^\\/""']+", Options);

    private static volatile HashSet<string> marked = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Programs you marked as AI tools yourself (their path without the version, see Rules.Stable).</summary>
    public static void Mark(IEnumerable<string> programs) => marked = new(programs, StringComparer.OrdinalIgnoreCase);
    public static bool IsMarked(string image) => marked.Count > 0 && marked.Contains(Rules.Stable(image));

    // Models on your own computer: made to run from a folder of their own, often as plain "python main.py".
    private static readonly HashSet<string> Local = new()
        { "ollama", "lmstudio", "jan", "gpt4all", "llama", "kobold", "openwebui", "anythingllm", "comfyui", "pinokio", "textgen", "sillytavern", "stability" };
    public static bool IsLocal(string id) => Local.Contains(id);

    public const string ScriptPrefix = "script:";

    /// <summary>Which script this is, for marking it alone and not everything Python will ever run; null when it cannot be told.</summary>
    public static string? ScriptOf(string image, string commandLine, string folder)
    {
        if (ScriptId.Script(Path.GetFileName(image), commandLine) is not { } s)
            return null;
        try
        {
            if (!s.Module && Path.IsPathFullyQualified(s.Name))
                return ScriptPrefix + Rules.Stable(Path.GetFullPath(s.Name));
            return folder.Length == 0 ? null : ScriptPrefix + Rules.Stable(s.Module ? folder + @"\-m " + s.Name : Path.GetFullPath(s.Name, folder));
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>"main.py · comfy": the script and the folder it is in.</summary>
    private static string ScriptName(string id)
    {
        var parts = id[ScriptPrefix.Length..].Split('\\');
        return parts[^1] + (parts.Length > 2 ? " · " + parts[^2] : "");
    }

    /// <summary>With the folder it works in, also a script that says nothing about itself in its command.</summary>
    public static Tool? Of(string image, string commandLine, Func<string> folder)
    {
        if (Of(image, commandLine) is { } known)
            return known;
        var name = Path.GetFileName(image);
        if (!ScriptId.IsPython(name) && !name.Equals("node.exe", StringComparison.OrdinalIgnoreCase))
            return null;
        var at = folder();
        if (marked.Count > 0 && ScriptOf(image, commandLine, at) is { } script && marked.Contains(script))
            return ById(script);
        // Only whole names of tools that run on your computer: "cursor-theme" or "claude-notes" is a project of yours.
        var where = Person.Replace(at, "$1");
        return All.FirstOrDefault(e => Local.Contains(e.Tool.Id) && Words.TryGetValue(e.Tool.Id, out var w) && w.IsMatch(where))?.Tool;
    }

    public static Tool? Of(string image, string commandLine)
    {
        if (image.Length == 0)
            return null;
        var name = Path.GetFileName(image);
        foreach (var e in All)
            if (e.Files.Contains(name, StringComparer.OrdinalIgnoreCase))
                return e.Tool;
        if (Find(Person.Replace(image, "$1"), false) is { } known)
            return known;
        if (IsMarked(image))
            return new Tool(Rules.Stable(image), Path.GetFileNameWithoutExtension(image), "", "");
        return Rules.Interpreters.Contains(name) ? Find(Person.Replace(commandLine, "$1"), true) : null;
    }

    private static Tool? Find(string text, bool command)
    {
        if (!Any.IsMatch(text))
            return null;
        foreach (var e in All)
            if (Words.TryGetValue(e.Tool.Id, out var w) && w.IsMatch(text) || command && Commands.TryGetValue(e.Tool.Id, out var c) && c.IsMatch(text))
                return e.Tool;
        foreach (var word in Loose)
            if (text.Contains(word, StringComparison.OrdinalIgnoreCase))
                return All.First(e => e.Words?.Split('|').Contains(word) == true).Tool;
        return null;
    }

    /// <summary>The tool behind an id from the records; an unknown id is a program you marked.</summary>
    public static Tool ById(string id) =>
        All.FirstOrDefault(e => e.Tool.Id == id)?.Tool ?? new Tool(id, id.StartsWith(ScriptPrefix) ? ScriptName(id) : Path.GetFileNameWithoutExtension(id), "", "");

    // --- Services: where a question to a model goes ------------------------------------------------

    private static readonly Dictionary<string, (string Name, string Country)> Services = new(StringComparer.OrdinalIgnoreCase);

    static AiTools()
    {
        void S(string name, string country, string hosts)
        {
            foreach (var h in hosts.Split(' '))
                Services[h] = (name, country);
        }
        S("Anthropic", "US", "anthropic.com claude.ai claude.com");
        S("OpenAI", "US", "openai.com chatgpt.com oaiusercontent.com openai.azure.com");
        S("Google Gemini", "US", "generativelanguage.googleapis.com cloudcode-pa.googleapis.com gemini.google.com antigravity.google");
        S("xAI", "US", "x.ai grok.com");
        S("GitHub Copilot", "US", "githubcopilot.com");
        S("Microsoft Copilot", "US", "copilot.microsoft.com");
        S("Cursor", "US", "cursor.sh cursor.com");
        S("Cognition", "US", "codeium.com windsurf.com devin.ai");
        S("Perplexity", "US", "perplexity.ai");
        S("OpenRouter", "US", "openrouter.ai");
        S("Groq", "US", "groq.com");
        S("Together AI", "US", "together.ai together.xyz");
        S("Fireworks AI", "US", "fireworks.ai");
        S("Cerebras", "US", "cerebras.ai");
        S("Replicate", "US", "replicate.com");
        S("Hugging Face", "US", "router.huggingface.co api-inference.huggingface.co");
        S("NVIDIA AI", "US", "integrate.api.nvidia.com");
        S("DeepInfra", "US", "deepinfra.com");
        S("SambaNova", "US", "sambanova.ai");
        S("Novita AI", "US", "novita.ai");
        S("Amp", "US", "ampcode.com");
        S("Factory", "US", "factory.ai");
        S("Warp", "US", "warp.dev");
        S("Kilo", "US", "kilo.ai kilocode.ai");
        S("Cline", "US", "cline.bot");
        S("Augment Code", "US", "augmentcode.com");
        S("OpenCode", "", "opencode.ai");
        S("Kiro", "US", "kiro.dev");
        S("Zed", "US", "cloud.zed.dev");
        S("Poe", "US", "poe.com");
        S("ElevenLabs", "US", "elevenlabs.io");
        S("Cohere", "CA", "cohere.com cohere.ai");
        S("Mistral AI", "FR", "mistral.ai");
        S("Scaleway AI", "FR", "api.scaleway.ai");
        S("OVHcloud AI", "FR", "ai.cloud.ovh.net");
        S("Aleph Alpha", "DE", "aleph-alpha.com");
        S("Black Forest Labs", "DE", "bfl.ai");
        S("DeepL", "DE", "deepl.com");
        S("Nebius", "NL", "studio.nebius.com tokenfactory.nebius.com");
        S("JetBrains AI", "CZ", "jetbrains.ai junie.jetbrains.com");
        S("Lovable", "SE", "lovable.dev");
        S("Proton Lumo", "CH", "lumo.proton.me");
        S("Stability AI", "GB", "stability.ai");
        S("Tabnine", "IL", "tabnine.com");
        S("AI21 Labs", "IL", "ai21.com");
        S("DeepSeek", "CN", "deepseek.com");
        S("Alibaba Qwen", "CN", "dashscope.aliyuncs.com dashscope-intl.aliyuncs.com qwen.ai tongyi.aliyun.com lingma.aliyun.com qoder.com");
        S("ModelScope", "CN", "api-inference.modelscope.cn");
        S("Moonshot AI", "CN", "moonshot.cn moonshot.ai kimi.com");
        S("Z.ai", "CN", "bigmodel.cn z.ai chatglm.cn");
        S("ByteDance", "CN", "ark.cn-beijing.volces.com doubao.com trae.ai trae.cn coze.cn coze.com");
        S("MiniMax", "CN", "minimax.io minimaxi.com minimaxi.chat");
        S("Baidu AI", "CN", "qianfan.baidubce.com yiyan.baidu.com comate.baidu.com");
        S("Tencent AI", "CN", "hunyuan.tencentcloudapi.com hunyuan.cloud.tencent.com yuanbao.tencent.com copilot.tencent.com codebuddy.ai");
        S("iFlytek", "CN", "xf-yun.com");
        S("SiliconFlow", "CN", "siliconflow.cn siliconflow.com");
        S("StepFun", "CN", "stepfun.com stepfun.ai");
        S("Baichuan", "CN", "baichuan-ai.com");
        S("01.AI", "CN", "lingyiwanwu.com");
        S("SenseTime", "CN", "sensenova.cn");
        S("Skywork", "CN", "skywork.ai");
        S("Manus", "", "manus.im");
        S("Preferred Networks", "JP", "preferredai.jp");
        S("Sakana AI", "JP", "sakana.ai");
        S("ELYZA", "JP", "elyza.ai");
        S("Upstage", "KR", "upstage.ai");
        S("Naver CLOVA", "KR", "clovastudio.stream.ntruss.com");
        S("wrtn", "KR", "wrtn.ai");
        S("Sarvam AI", "IN", "sarvam.ai");
    }

    /// <summary>"api.deepseek.com" → DeepSeek, CN. A name that only looks like one ("notdeepseek.com") is not it.</summary>
    public static (string Name, string Country)? Service(string? host)
    {
        for (var h = host; !string.IsNullOrEmpty(h);)
        {
            if (Services.TryGetValue(h, out var s))
                return s;
            var dot = h.IndexOf('.');
            h = dot < 0 ? null : h[(dot + 1)..];
        }
        // bedrock-runtime.<region>.amazonaws.com: the region stands in the middle.
        return host != null && host.StartsWith("bedrock-runtime", StringComparison.OrdinalIgnoreCase) && host.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase)
            ? ("Amazon Bedrock", "US") : null;
    }
}
