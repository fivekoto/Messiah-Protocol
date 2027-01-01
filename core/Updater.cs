using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Messiah.Core;

internal sealed record UpdateFile(string Path, string Sha256, long Size);

internal sealed record UpdateManifest(string Product, string Version, string Published, string Zip, string ZipSha256, long ZipSize, List<UpdateFile> Files);

/// <summary>
/// Updates from the official GitHub releases. Once a day (if you allow it) the guard asks GitHub for the latest
/// release and reads its manifest. The manifest lists every file with its SHA-256 and is signed with the release key
/// (UpdateKey): a release that is not signed by it, or is not newer than this one, is ignored. Installing happens
/// only when you press "Install" in the window: the guard downloads the files into its own folder (only SYSTEM and
/// administrators can write there), checks every hash, then the new guard replaces the files. If the new guard
/// does not start, the old files are put back.
/// </summary>
internal sealed class Updater
{
    public const string Repo = "fivekoto/Messiah-Protocol";
    private const string RepoPage = "https://github.com/" + Repo + "/";
    public static readonly string Dir = Path.Combine(Paths.DataDir, "update");
    private static readonly string Stage = Path.Combine(Dir, "stage");
    private static readonly string Previous = Path.Combine(Dir, "previous");
    private static readonly string ResultFile = Path.Combine(Dir, "result.txt");
    public static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Messiah");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const long MaxZip = 1L << 30;

    public static Version Current
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    private readonly SignalBus bus;
    private readonly Store store;
    private readonly Func<Config> config;
    private readonly object gate = new();
    private readonly DateTime started = DateTime.Now;
    private string phase = "idle";
    private int percent;
    private string? error;
    private UpdateManifest? found;
    private string? zipUrl, notes, page;
    private Task? work;
    private bool cleaned;

    public Updater(SignalBus bus, Store store, Func<Config> config)
    {
        this.bus = bus;
        this.store = store;
        this.config = config;
    }

    public string? Available
    {
        get { lock (gate) return found?.Version; }
    }

    public object State()
    {
        lock (gate)
            return new
            {
                Current = Current.ToString(3),
                CheckOn = config().UpdateCheck,
                Signed = UpdateKey.Public.Length > 0,
                LastCheck = store.GetState("updateCheckedAt"),
                Phase = phase,
                Percent = percent,
                Error = error,
                Available = found == null ? null : new { found.Version, found.Published, Size = found.ZipSize, Notes = notes, Page = page },
            };
    }

    /// <summary>From the guard's loop: tidies up after an update, and checks once a day if allowed.</summary>
    public void Tick()
    {
        var up = DateTime.Now - started;
        if (!cleaned && up > TimeSpan.FromMinutes(1))
        {
            cleaned = true;
            CleanUp();
        }
        if (!config().UpdateCheck || UpdateKey.Public.Length == 0 || up < TimeSpan.FromMinutes(2))
            return;
        bool failed;
        lock (gate)
            failed = phase == "error";
        // Without internet at the daily check it asks again in an hour, not tomorrow.
        if (Due(store.GetState("updateCheckedAt"), DateTime.Now, failed ? 1 : 23))
            Begin(Check);
    }

    /// <summary>You opened the window: a new version should not wait for tomorrow. At most once an hour.</summary>
    public bool Opened() =>
        config().UpdateCheck && UpdateKey.Public.Length > 0 && Due(store.GetState("updateCheckedAt"), DateTime.Now, 1) && Begin(Check);

    /// <summary>A check in the future (the clock was moved back) does not count.</summary>
    internal static bool Due(string? checkedAt, DateTime now, int hours) =>
        !DateTime.TryParse(checkedAt, out var last) || last > now || now - last >= TimeSpan.FromHours(hours);

    public bool CheckNow()
    {
        if (UpdateKey.Public.Length == 0)
            throw new InvalidOperationException(T("Тази версия няма ключ за проверка на изданията и не се обновява сама."));
        return Begin(Check);
    }

    public bool Install()
    {
        lock (gate)
            if (found == null)
                throw new InvalidOperationException(T("Няма нова версия за инсталиране."));
        return Begin(DownloadAndApply);
    }

    private bool Begin(Func<Task> job)
    {
        lock (gate)
        {
            if (work is { IsCompleted: false })
                return false;
            work = Task.Run(async () =>
            {
                try
                {
                    await job();
                }
                catch (Exception ex)
                {
                    var text = ex switch
                    {
                        HttpRequestException or TaskCanceledException => T("GitHub не отговаря. Опитай по-късно."),
                        _ => ex.Message,
                    };
                    lock (gate)
                    {
                        phase = "error";
                        error = text;
                    }
                    bus.Info(T("Обновяване: ") + text);
                }
            });
            return true;
        }
    }

    private static HttpClient Http()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Messiah-Updater");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    private async Task Check()
    {
        lock (gate)
        {
            phase = "checking";
            error = null;
            percent = 0;
        }
        store.SetState("updateCheckedAt", DateTime.Now.ToString("O"));
        using var http = Http();
        using var res = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        if (res.StatusCode == HttpStatusCode.NotFound)
        {
            lock (gate)
            {
                phase = "idle";
                found = null;
            }
            return;
        }
        res.EnsureSuccessStatusCode();
        var release = JsonNode.Parse(await res.Content.ReadAsStringAsync())!;
        var assets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var a in release["assets"]?.AsArray() ?? new JsonArray())
            if (a?["name"]?.GetValue<string>() is { } name && a["browser_download_url"]?.GetValue<string>() is { } url)
                assets[name] = url;
        if (!assets.TryGetValue("manifest.json", out var manifestUrl) || !assets.TryGetValue("manifest.sig", out var sigUrl))
            throw new InvalidDataException(T("Последното издание няма подпис. Нищо не е инсталирано."));

        var manifestBytes = await Get(http, manifestUrl, 1 << 20);
        var sig = Convert.FromBase64String(Encoding.ASCII.GetString(await Get(http, sigUrl, 4096)).Trim());
        var m = Verify(manifestBytes, sig);
        if (!assets.TryGetValue(m.Zip, out var zip))
            throw new InvalidDataException(T("В изданието липсва ") + m.Zip + ".");
        var newer = Version.Parse(m.Version) > Current;
        var link = release["html_url"]?.GetValue<string>();
        lock (gate)
        {
            phase = "idle";
            found = newer ? m : null;
            zipUrl = zip;
            notes = Rules.Cut(release["body"]?.GetValue<string>() ?? "", 4000);
            page = link != null && link.StartsWith(RepoPage, StringComparison.Ordinal) ? link : null;
        }
        if (newer)
            bus.Info(T($"Има нова версия на Messiah: {m.Version}."));
    }

    private static async Task<byte[]> Get(HttpClient http, string url, int max)
    {
        using var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        res.EnsureSuccessStatusCode();
        await using var s = await res.Content.ReadAsStreamAsync();
        using var mem = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await s.ReadAsync(buf)) > 0)
        {
            if (mem.Length + n > max)
                throw new InvalidDataException(T("Файлът на изданието е твърде голям."));
            mem.Write(buf, 0, n);
        }
        return mem.ToArray();
    }

    /// <summary>The manifest, if it is signed with the release key. Otherwise an error: nothing is trusted.</summary>
    public static UpdateManifest Verify(byte[] manifest, byte[] sig)
    {
        if (UpdateKey.Public.Length == 0)
            throw new InvalidOperationException(T("Тази версия няма ключ за проверка на изданията."));
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateKey.Public), out _);
        if (!key.VerifyData(manifest, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException(T("Подписът на изданието не е верен. Нищо не е инсталирано."));
        var m = JsonSerializer.Deserialize<UpdateManifest>(manifest, Json) ?? throw new InvalidDataException(T("Празно издание."));
        if (m.Product != "Messiah" || !Version.TryParse(m.Version, out _) || m.Files is not { Count: > 0 } ||
            m.Zip.IndexOfAny(['/', '\\', ':']) >= 0 || m.ZipSize is <= 0 or > MaxZip)
            throw new InvalidDataException(T("Изданието не е за Messiah или е повредено."));
        foreach (var need in new[] { @"Core\Messiah.Core.exe", "Messiah.exe" })
            if (!m.Files.Any(f => f.Path.Equals(need, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(T("В изданието липсва ") + need + ".");
        foreach (var f in m.Files)
            Norm(f.Path);
        return m;
    }

    /// <summary>A file's place inside the release: relative, no "..", no drive.</summary>
    private static string Norm(string path)
    {
        var p = path.Replace('/', '\\');
        if (p.Length == 0 || Path.IsPathRooted(p) || p.Contains(':') || p.Split('\\').Any(part => part is "" or "." or ".."))
            throw new InvalidDataException(T("Неправилно име на файл в изданието: ") + path);
        return p;
    }

    private static string Sha256(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    private async Task DownloadAndApply()
    {
        UpdateManifest m;
        string url;
        lock (gate)
        {
            m = found!;
            url = zipUrl!;
            phase = "downloading";
            percent = 0;
            error = null;
        }
        Directory.CreateDirectory(Dir);
        var zip = Path.Combine(Dir, m.Zip);
        using (var http = Http())
        using (var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            res.EnsureSuccessStatusCode();
            await using var src = await res.Content.ReadAsStreamAsync();
            await using var dst = File.Create(zip);
            var buf = new byte[1 << 16];
            long got = 0;
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                got += n;
                if (got > m.ZipSize)
                    throw new InvalidDataException(T("Сваленият файл е по-голям от подписания. Нищо не е инсталирано."));
                await dst.WriteAsync(buf.AsMemory(0, n));
                lock (gate)
                    percent = (int)(got * 100 / m.ZipSize);
            }
        }

        lock (gate)
            phase = "verifying";
        Unpack(m, zip, Stage);
        File.Delete(zip);

        lock (gate)
            phase = "installing";
        bus.Info(T($"Обновяване до {m.Version}: подписът и всички файлове са проверени. Messiah спира за малко, за да се подменят."));
        File.Delete(ResultFile);
        Process.Start(new ProcessStartInfo(Path.Combine(Stage, @"Core\Messiah.Core.exe"))
        {
            ArgumentList = { "--apply", m.Version },
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }

    /// <summary>
    /// Unpacks a release into an empty folder: the zip must match the signed manifest, hold only the files it
    /// lists, and every file must match its hash. Throws at the first difference.
    /// </summary>
    internal static void Unpack(UpdateManifest m, string zip, string into)
    {
        if (!Sha256(zip).Equals(m.ZipSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T("Сваленият файл не съвпада с подписаното издание. Нищо не е инсталирано."));
        into = Path.GetFullPath(into);
        if (Directory.Exists(into))
            Directory.Delete(into, recursive: true);
        Directory.CreateDirectory(into);
        var wanted = m.Files.ToDictionary(f => Norm(f.Path), StringComparer.OrdinalIgnoreCase);
        using (var archive = ZipFile.OpenRead(zip))
        {
            foreach (var e in archive.Entries)
            {
                if (e.FullName.EndsWith('/'))
                    continue;
                var name = Norm(e.FullName);
                if (!wanted.ContainsKey(name))
                    throw new InvalidDataException(T("Неподписан файл в изданието: ") + name + T(". Нищо не е инсталирано."));
                var target = Path.GetFullPath(Path.Combine(into, name));
                if (!target.StartsWith(into + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(T("Неправилно име на файл в изданието: ") + name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                e.ExtractToFile(target);
            }
        }
        foreach (var (name, f) in wanted)
        {
            var p = Path.Combine(into, name);
            if (!File.Exists(p) || !Sha256(p).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(T("Файлът ") + name + T(" не съвпада с подписаното издание. Нищо не е инсталирано."));
        }
    }

    /// <summary>Messiah.Core.exe verify &lt;folder&gt;: checks a downloaded release (manifest.json, manifest.sig, the zip) by hand.</summary>
    public static int VerifyFolder(string folder)
    {
        var temp = Path.Combine(Path.GetTempPath(), "Messiah-verify-" + Guid.NewGuid().ToString("N"));
        try
        {
            var m = Verify(File.ReadAllBytes(Path.Combine(folder, "manifest.json")),
                Convert.FromBase64String(File.ReadAllText(Path.Combine(folder, "manifest.sig")).Trim()));
            Unpack(m, Path.Combine(folder, m.Zip), temp);
            Console.WriteLine(T($"Изданието {m.Version} е подписано с ключа на Messiah и всички {m.Files.Count} файла съвпадат."));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or FormatException or CryptographicException or JsonException)
        {
            Console.WriteLine(T("НЕ Е ВЯРНО: ") + ex.Message);
            return 1;
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    /// <summary>After an update: says how it went, and removes the old files that were still in use.</summary>
    private void CleanUp()
    {
        try
        {
            if (File.Exists(ResultFile))
            {
                bus.Info(File.ReadAllText(ResultFile).Trim());
                File.Delete(ResultFile);
            }
        }
        catch { }
        foreach (var old in SafeList(() => Directory.EnumerateFileSystemEntries(InstallDir, "*.old-*", SearchOption.AllDirectories)))
        {
            try
            {
                if (Directory.Exists(old))
                    Directory.Delete(old, recursive: true);
                else
                    File.Delete(old);
            }
            catch { } // still in use: next time
        }
        try
        {
            if (Directory.Exists(Stage))
                Directory.Delete(Stage, recursive: true);
        }
        catch { }
    }

    private static List<string> SafeList(Func<IEnumerable<string>> list)
    {
        try { return list().ToList(); }
        catch { return new(); }
    }

    // --- The replacing, done by the new guard from the update folder ---------------------------------------------

    /// <summary>
    /// Messiah.Core.exe --apply &lt;version&gt;, started by the old guard from the checked update folder. Stops the
    /// service, keeps a copy of the old files, puts in the new ones and starts the service. A running window is
    /// renamed (Windows allows that) and restarts itself when it sees the new file. If the new guard does not start,
    /// the old files go back.
    /// </summary>
    public static int Apply(string version)
    {
        var log = Path.Combine(Paths.DataDir, "logs", $"update-{DateTime.Now:yyyyMMdd}.log");
        void Log(string text)
        {
            try { File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss} {Pick(text, Lang.Default)}\r\n"); } catch { }
        }
        var self = Path.GetFullPath(Environment.ProcessPath ?? "");
        if (!self.StartsWith(Stage + "\\", StringComparison.OrdinalIgnoreCase) || !Paths.IsElevated())
        {
            Log(T("--apply работи само от папката за обновяване, като услугата."));
            return 2;
        }
        Log(T($"Обновяване до {version}"));
        try
        {
            StopService(Log);
            if (Directory.Exists(Previous))
                Directory.Delete(Previous, recursive: true);
            Copy(InstallDir, Previous, Log);
            Log(T("Старите файлове са запазени."));
            Copy(Stage, InstallDir, Log);
            Log(T("Новите файлове са на мястото си."));
            if (StartService(Log))
            {
                // Plain Bulgarian: after a failed update an older version reads this. Lang.Patterns has its English.
                File.WriteAllText(ResultFile, $"Messiah е обновен до {version}.");
                Log(T("Готово."));
                return 0;
            }
            throw new InvalidOperationException(T("новата версия не тръгна"));
        }
        catch (Exception ex)
        {
            Log(T("Неуспех: ") + ex.Message + T(". Връщане на старите файлове."));
            try
            {
                StopService(Log);
                if (Directory.Exists(Previous))
                    Copy(Previous, InstallDir, Log);
                StartService(Log);
            }
            catch (Exception again)
            {
                Log(T("И връщането не успя: ") + again.Message);
            }
            try { File.WriteAllText(ResultFile, $"Обновяването до {version} не успя ({Pick(ex.Message, "bg")}). Старата версия е върната."); } catch { }
            return 1;
        }
    }

    private static void StopService(Action<string> log)
    {
        using var sc = new ServiceController("Messiah");
        sc.Refresh();
        if (sc.Status != ServiceControllerStatus.Stopped)
        {
            if (sc.Status != ServiceControllerStatus.StopPending)
                sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
        }
        log(T("Услугата е спряна."));
    }

    private static bool StartService(Action<string> log)
    {
        using var sc = new ServiceController("Messiah");
        sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        Thread.Sleep(5000); // still running a moment later?
        sc.Refresh();
        log(T("Услугата: ") + sc.Status);
        return sc.Status == ServiceControllerStatus.Running;
    }

    /// <summary>Copies a whole install layout. Files in use are renamed out of the way first (*.old-...).</summary>
    internal static void Copy(string from, string to, Action<string> log)
    {
        var stamp = DateTime.Now.Ticks;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(from, file);
            if (name.Contains(".old-"))
                continue;
            var target = Path.Combine(to, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Copy(file, target, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < 15)
                {
                    // In use: the window that is still open, or the old guard that is still exiting.
                    try
                    {
                        File.Move(target, $"{target}.old-{stamp}");
                        continue;
                    }
                    catch (IOException) { }
                    Thread.Sleep(1000);
                }
            }
        }
    }
}
