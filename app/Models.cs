using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Messiah;

/// <summary>What the computer has for a model: the memory of the strongest video card and what Windows can still give out.</summary>
internal readonly record struct Room(long Card, string CardName, long Ram, long Free)
{
    public static Room Now()
    {
        var m = new Status { Length = (uint)Marshal.SizeOf<Status>() };
        GlobalMemoryStatusEx(ref m);
        var (card, name) = Strongest();
        return new(card, name, (long)m.TotalPhys, (long)m.AvailPageFile);
    }

    private static (long, string) Strongest()
    {
        var best = (Memory: 0L, Name: "");
        try
        {
            var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(ref id, out var factory) != 0)
                return best;
            T Method<T>(nint on, int place) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(on), place * nint.Size));
            for (uint i = 0; i < 16 && Method<Enumerate>(factory, 12)(factory, i, out var adapter) == 0; i++)
            {
                if (Method<Describe>(adapter, 10)(adapter, out var d) == 0 && (d.Flags & 2) == 0 && (long)d.VideoMemory > best.Memory) // 2: drawn by the processor
                    best = ((long)d.VideoMemory, d.Name);
                Marshal.Release(adapter);
            }
            Marshal.Release(factory);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException) { }
        return best;
    }

    private delegate int Enumerate(nint self, uint index, out nint adapter);
    private delegate int Describe(nint self, out Card1 description);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Card1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
        public uint Vendor, Device, SubSystem, Revision;
        public nuint VideoMemory, SystemMemory, SharedMemory;
        public long Luid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid id, out nint factory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref Status status);
}

/// <summary>
/// Models for the conversation: the ones already on this computer, and a few that Messiah can download. Every download has a
/// fixed address, size and fingerprint written here: a file that differs by one byte is deleted. Nothing is downloaded
/// before the person presses the button that says how big it is.
/// </summary>
internal static class Models
{
    private const long Gb = 1L << 30;

    public sealed record Offer(string Id, string Name, string File, string Url, long Size, string Sha, long Card, long Ram, string Maker);
    public sealed record Local(string Path, string Name, long Size);

    private static string At(string maker, string repo, string revision, string file) => $"https://huggingface.co/{maker}/{repo}/resolve/{revision}/{file}";

    /// <summary>
    /// The first that fits is the suggested one; all are free to use (Apache 2.0). Card and Ram: from how much memory.
    /// Google publishes its own files; Qwen does not for these, so they are the ones Unsloth made from Qwen's.
    /// </summary>
    public static readonly Offer[] Offers =
    [
        new("gemma-26b", "Gemma 4 26B", "gemma-4-26B_q4_0-it.gguf", At("google", "gemma-4-26B-A4B-it-qat-q4_0-gguf", "d1c082be9cf3c8a514acf63b8761f4b41935842e", "gemma-4-26B_q4_0-it.gguf"),
            14439363584, "3eca3b8f6d7baf218a7dd6bba5fb59a56ee25fe2d567b6f5f589b4f697eca51d", 20 * Gb, long.MaxValue, "Google"),
        new("gemma-12b", "Gemma 4 12B", "gemma-4-12b-it-qat-q4_0.gguf", At("google", "gemma-4-12B-it-qat-q4_0-gguf", "29d097773436b69ff9feafd636ab4cf873786537", "gemma-4-12b-it-qat-q4_0.gguf"),
            6975879296, "93567e57a8fe10b23569b9d9ec38cd005deedf71e29477c421a4b83f418a538b", 11 * Gb, long.MaxValue, "Google"),
        new("gemma-e4b", "Gemma 4 E4B", "gemma-4-E4B_q4_0-it.gguf", At("google", "gemma-4-E4B-it-qat-q4_0-gguf", "4b4a2c1d584be7264f87aac328a1bc739ce81b6c", "gemma-4-E4B_q4_0-it.gguf"),
            5154941280, "676c35070db6dbe52f93e9c864ee0fba4eddea94b9c875d9cb10daff453fbaee", 7 * Gb, 23 * Gb, "Google"),
        new("qwen-27b", "Qwen 3.8 27B", "Qwen3.8-27B-UD-Q4_K_M.gguf", At("unsloth", "Qwen3.8-27B-GGUF", "4af51b3542f775b0a8e4b310bfb3f17e01c306c9", "Qwen3.8-27B-UD-Q4_K_M.gguf"),
            16564259744, "1bce504dfecd84153666928a41d8a66706f0158d3a317bc5196b72819d7dc529", 22 * Gb, long.MaxValue, "Qwen (Alibaba)"),
        new("qwen-9b", "Qwen 3.5 9B", "Qwen3.5-9B-Q4_K_M.gguf", At("unsloth", "Qwen3.5-9B-GGUF", "3885219b6810b007914f3a7950a8d1b469d598a5", "Qwen3.5-9B-Q4_K_M.gguf"),
            5680522464, "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8", 7 * Gb, long.MaxValue, "Qwen (Alibaba)"),
        new("gemma-e2b", "Gemma 4 E2B", "gemma-4-E2B_q4_0-it.gguf", At("google", "gemma-4-E2B-it-qat-q4_0-gguf", "675cff42a74c774d6cb76f76d8eacb49b48c9b93", "gemma-4-E2B_q4_0-it.gguf"),
            3349516256, "fa401b55b07ee70a54c6dae3903c783a6e65064312529ea57175cb5f8dec6634", 5 * Gb, 11 * Gb, "Google"),
    ];

    /// <summary>What runs a model: llama.cpp, for any video card, or the processor when there is none.</summary>
    public static readonly Offer Runner = new("runner", "llama.cpp", "llama-b13888.zip", "https://github.com/ggml-org/llama.cpp/releases/download/b13888/llama-b13888-bin-win-vulkan-x64.zip",
        31272953, "bae4a536703de6e863d8f9a71842ec0cf58b8a2de18e0decde42a79c1b8250da", 0, 0, "ggml-org");

    public static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Messiah");
    public static string RunnerExe => Path.Combine(Home, "llama-b13888", "llama-server.exe");

    /// <summary>The strongest that this computer carries well; null if it has too little even for the smallest.</summary>
    public static Offer? Best(Room room) => Carried(room).FirstOrDefault();

    /// <summary>The ones this computer carries: on the video card, or the small ones on the processor.</summary>
    public static IEnumerable<Offer> Carried(Room room) => Offers.Where(o => room.Card >= o.Card) is var on && on.Any() ? on : Offers.Where(o => room.Ram >= o.Ram);

    /// <summary>The memory a loaded model takes from Windows, with the room for the conversation. Measured: a 6.5 GB file takes about 9.</summary>
    public static long Needs(long size) => size + size / 5 + Gb;

    /// <summary>Is there room without pushing everything else out? At least 3 GB must be left for the other programs.</summary>
    public static bool Fits(long size, Room room) => room.Free - Needs(size) >= 3 * Gb;

    // --- On this computer ------------------------------------------------------------------------------------------

    /// <summary>Where programs for models keep them, and folders on the drives that are named for it. No other folder is looked into.</summary>
    public static List<string> Places()
    {
        var me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var all = new List<string> { Path.Combine(Home, "models"), Path.Combine(me, ".lmstudio", "models"), Path.Combine(me, ".cache", "lm-studio", "models"), Path.Combine(me, ".cache", "huggingface", "hub"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Jan", "data", "llamacpp", "models") };
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(me, ".lmstudio", "settings.json")))?["downloadsFolder"]?.ToString() is { Length: > 3 } chosen)
                all.Add(chosen);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            try { all.AddRange(Directory.EnumerateDirectories(drive.RootDirectory.FullName).Where(d => Regex.IsMatch(Path.GetFileName(d), @"(^|[ _-])(ai|llm|gguf|models|kobold\w*|lm ?studio)($|[ _-])", RegexOptions.IgnoreCase))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return all.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<Local> Here(IEnumerable<string>? places = null)
    {
        var found = new Dictionary<string, Local>(StringComparer.OrdinalIgnoreCase);
        var how = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (var place in places ?? Places())
            try
            {
                foreach (var file in new DirectoryInfo(place).EnumerateFiles("*.gguf", how).Take(300))
                    if (Talks(file.Name, SizeOf(file)))
                        found.TryAdd(file.Name, new(file.FullName, Path.GetFileNameWithoutExtension(file.Name), SizeOf(file)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found.Values.OrderByDescending(f => f.Size).Take(40).ToList();
    }

    /// <summary>The cache of Hugging Face holds links: the size is that of the file behind them.</summary>
    public static long SizeOf(FileInfo f) => f.LinkTarget == null ? f.Length : f.ResolveLinkTarget(true) is FileInfo { Exists: true } real ? real.Length : 0;

    /// <summary>Not parts for pictures, not models for search, not the later pieces of a split one.</summary>
    internal static bool Talks(string name, long size) => size > 400L << 20 && !Regex.IsMatch(name, @"mmproj|embed|rerank|whisper|-tts|draft|-mtp\b", RegexOptions.IgnoreCase)
        && !(Regex.Match(name, @"-(\d{5})-of-\d{5}\.gguf$", RegexOptions.IgnoreCase) is { Success: true } part && part.Groups[1].Value != "00001");

    /// <summary>A real model file begins with these four letters.</summary>
    public static bool IsModel(string path)
    {
        try
        {
            using var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> head = stackalloc byte[4];
            return f.ReadAtLeast(head, 4, false) == 4 && head.SequenceEqual("GGUF"u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>The system drive if it keeps 20 GB free, otherwise the drive of this computer with the most room.</summary>
    public static string FolderFor(long size)
    {
        var mine = Path.Combine(Home, "models");
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList();
        var system = drives.FirstOrDefault(d => mine.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));
        if (system == null || system.AvailableFreeSpace - size >= 20 * Gb)
            return mine;
        var roomy = drives.MaxBy(d => d.AvailableFreeSpace)!;
        return roomy.Name == system.Name ? mine : Path.Combine(roomy.Name, "Messiah models");
    }

    /// <summary>Where Messiah puts what it downloads, on any drive.</summary>
    public static List<string> Folders()
    {
        var all = new List<string> { Path.Combine(Home, "models") };
        all.AddRange(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => Path.Combine(d.Name, "Messiah models")));
        return all;
    }

    /// <summary>Downloaded by Messiah: one of its own files in one of its own folders. Only these can be deleted from Messiah.</summary>
    public static bool Mine(string file, IEnumerable<string>? folders = null) =>
        Path.IsPathFullyQualified(file) && Path.GetFullPath(file) is var full
        && Offers.Any(o => o.File.Equals(Path.GetFileName(full), StringComparison.OrdinalIgnoreCase))
        && (folders ?? Folders()).Any(f => Path.GetFullPath(f).Equals(Path.GetDirectoryName(full), StringComparison.OrdinalIgnoreCase));

    /// <summary>The unfinished download of this model, if one was stopped.</summary>
    public static FileInfo? Part(Offer offer, IEnumerable<string>? folders = null) =>
        (folders ?? Folders()).Select(f => new FileInfo(Path.Combine(f, offer.File + ".part"))).FirstOrDefault(f => f.Exists);

    // --- Downloading -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Downloads to a ".part" next to the place, goes on from where it stopped last time, checks the fingerprint and only
    /// then gives the file its name.
    /// </summary>
    public static async Task Download(Offer what, string file, Action<long, long> progress, CancellationToken stop)
    {
        var folder = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(folder);
        var part = file + ".part";
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (what.Size > 0 && have > what.Size)
        {
            File.Delete(part);
            have = 0;
        }
        if (what.Size > 0 && new DriveInfo(Path.GetPathRoot(Path.GetFullPath(file))!).AvailableFreeSpace < what.Size - have + 2 * Gb)
            throw new InvalidOperationException(Lang.T($"Няма място на диска: трябват още {(what.Size - have + 2 * Gb) / (double)Gb:0.0} GB на {Path.GetPathRoot(file)}"));

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Messiah");
        for (var tries = 0; what.Size == 0 || have < what.Size; tries++)
            try
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, what.Url);
                if (have > 0)
                    ask.Headers.Range = new RangeHeaderValue(have, null);
                using var reply = await http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, stop);
                if (reply.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    break; // all of it is here
                reply.EnsureSuccessStatusCode();
                if (have > 0 && reply.StatusCode != HttpStatusCode.PartialContent)
                    have = 0; // the server starts from the beginning
                var total = what.Size > 0 ? what.Size : have + (reply.Content.Headers.ContentLength ?? 0);
                await using var from = await reply.Content.ReadAsStreamAsync(stop);
                await using var to = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read);
                var buffer = new byte[1 << 17];
                while (true)
                {
                    using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    quiet.CancelAfter(TimeSpan.FromSeconds(60)); // a line that went silent is opened again
                    var n = await from.ReadAsync(buffer, quiet.Token);
                    if (n == 0)
                        break;
                    await to.WriteAsync(buffer.AsMemory(0, n), stop);
                    have += n;
                    tries = 0;
                    if (have > (what.Size > 0 ? what.Size : 300L << 20))
                        throw new InvalidOperationException(Lang.T("Изтегленото не е това, което трябва. Изтрито е."));
                    progress(have, total);
                }
                if (what.Size == 0)
                    break;
            }
            catch (InvalidOperationException) { File.Delete(part); throw; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException && !stop.IsCancellationRequested)
            {
                if (tries >= 4)
                    throw new InvalidOperationException(Lang.T($"Изтеглянето прекъсна: {ex.Message} Натисни пак, за да продължи оттам, докъдето е стигнало."));
                await Task.Delay(TimeSpan.FromSeconds(2 * (tries + 1)), stop);
                have = File.Exists(part) ? new FileInfo(part).Length : 0;
            }

        progress(-1, 0); // checking
        string sha;
        await using (var f = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
            sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, stop));
        if (sha != what.Sha)
        {
            File.Delete(part);
            throw new InvalidOperationException(Lang.T("Изтегленото не е това, което трябва. Изтрито е."));
        }
        File.Move(part, file, overwrite: true);
    }

    /// <summary>The checked zip, unpacked next to its final place and then renamed: never a half of it.</summary>
    public static void Unpack(string zip, string folder)
    {
        var fresh = folder + ".new";
        if (Directory.Exists(fresh))
            Directory.Delete(fresh, true);
        ZipFile.ExtractToDirectory(zip, fresh); // refuses names that lead outside the folder
        var inner = Directory.EnumerateFiles(fresh, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new InvalidOperationException(Lang.T("Изтегленото не е това, което трябва. Изтрито е."));
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.Move(Path.GetDirectoryName(inner)!, folder);
        if (Directory.Exists(fresh))
            Directory.Delete(fresh, true);
        File.Delete(zip);
    }
}
