using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Messiah;

/// <summary>
/// Loads the chosen model when a question comes and lets it go when nobody has asked for a while, so the video card is free
/// again. It listens only on this computer, behind a key made anew each time, and ends together with Messiah.
/// </summary>
internal sealed class Engine(Func<string> exe, TimeSpan idle) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Queue<string> said = new();
    private Process? run;
    private nint job;
    private string file = "", url = "", key = "";
    private int using_;
    private volatile bool leave;
    private DateTime quiet;
    private long took;

    /// <summary>Seconds until the memory is freed by itself; 0 when nothing is loaded or an answer is being written.</summary>
    public int Left => Loaded == null || Volatile.Read(ref using_) > 0 ? 0 : Math.Max(1, (int)(quiet + idle - DateTime.UtcNow).TotalSeconds);

    /// <summary>About how much memory the loaded model took.</summary>
    public long Took => Loaded == null ? 0 : took;
    private System.Threading.Timer? later;

    /// <summary>The file of the model in memory now, or null.</summary>
    public string? Loaded => run is { HasExited: false } && url.Length > 0 ? file : null;

    /// <summary>The address and the key, with the model loaded. Dispose what comes back when the answer is ready.</summary>
    public async Task<Use> Ready(string model, Action loading, CancellationToken stop)
    {
        leave = false;
        Interlocked.Increment(ref using_);
        try
        {
            await gate.WaitAsync(stop);
            try
            {
                if (Loaded != model)
                {
                    End();
                    loading();
                    var before = Room.Now().Free;
                    await Begin(model, stop);
                    took = Math.Max(0, before - Room.Now().Free);
                }
                return new Use(this, url, key);
            }
            catch
            {
                if (Loaded != model)
                    End();
                throw;
            }
            finally { gate.Release(); }
        }
        catch
        {
            Done();
            throw;
        }
    }

    public sealed class Use(Engine engine, string url, string key) : IDisposable
    {
        private int done;
        public string Url => url;
        public string Key => key;
        public void Dispose() { if (Interlocked.Exchange(ref done, 1) == 0) engine.Done(); }
    }

    private void Done()
    {
        quiet = DateTime.UtcNow;
        var busy = Interlocked.Decrement(ref using_) > 0;
        later ??= new System.Threading.Timer(_ => LetGo());
        later.Change(leave && !busy ? TimeSpan.Zero : idle, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Nobody waits for an answer any more: frees the memory now, or as soon as the stopped answer has ended.</summary>
    public void Leave()
    {
        leave = true;
        LetGo();
    }

    /// <summary>Frees the memory, unless an answer is being written now.</summary>
    public void LetGo()
    {
        if (Volatile.Read(ref using_) > 0 || !gate.Wait(0))
            return;
        try
        {
            if (Volatile.Read(ref using_) == 0)
                End();
        }
        finally { gate.Release(); }
    }

    private async Task Begin(string model, CancellationToken stop)
    {
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true })
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }
        key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var start = new ProcessStartInfo(exe()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(exe())! };
        // 16384: the facts and a few questions. One conversation at a time. What does not fit the card stays in ordinary memory.
        foreach (var a in new[] { "--model", model, "--host", "127.0.0.1", "--port", port.ToString(), "--ctx-size", "16384", "--parallel", "1", "--cache-ram", "0", "--jinja", "--reasoning", "off", "--no-webui", "--no-slots" })
            start.ArgumentList.Add(a);
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name); // settings of another program must not open it to the network
        start.Environment["LLAMA_API_KEY"] = key; // not on the command line, where any program can read it
        lock (said)
            said.Clear();
        var p = Process.Start(start) ?? throw new InvalidOperationException(Lang.T("Моделът не се зареди."));
        run = p;
        file = model;
        Tie(p);
        void Heard(object _, DataReceivedEventArgs e)
        {
            if (e.Data is not { Length: > 0 } line) return;
            lock (said)
            {
                said.Enqueue(line);
                while (said.Count > 40) said.Dequeue();
            }
        }
        p.OutputDataReceived += Heard;
        p.ErrorDataReceived += Heard;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        for (var clock = Stopwatch.StartNew(); ; await Task.Delay(300, stop))
        {
            if (p.HasExited)
                throw new InvalidOperationException(WhyNot(p.ExitCode));
            if (clock.Elapsed > TimeSpan.FromMinutes(5))
                throw new InvalidOperationException(Lang.T("Моделът не се зареди за 5 минути."));
            try
            {
                using var health = await http.GetAsync($"http://127.0.0.1:{port}/health", stop);
                if (health.IsSuccessStatusCode)
                    break;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !stop.IsCancellationRequested) { }
        }
        url = $"http://127.0.0.1:{port}/v1";
    }

    private string WhyNot(int code)
    {
        if (code == unchecked((int)0xC0000135))
            return Lang.T("Моделът не се зареди: в Windows липсва „Visual C++ Redistributable“ на Microsoft.");
        string all;
        lock (said)
            all = string.Join("\n", said);
        if (System.Text.RegularExpressions.Regex.IsMatch(all, "out of memory|failed to allocate|OutOfDeviceMemory|unable to allocate", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return Lang.T("Паметта не стигна за този модел. Затвори нещо голямо или избери по-малък.");
        var line = all.Split('\n').LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? "";
        return Lang.T($"Моделът не се зареди (код {code}). {(line.Length > 200 ? line[..200] : line)}");
    }

    private void End()
    {
        url = "";
        file = "";
        if (run is { } p)
        {
            run = null;
            try { p.Kill(entireProcessTree: true); p.WaitForExit(5000); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            p.Dispose();
        }
        if (job != 0)
        {
            CloseHandle(job);
            job = 0;
        }
    }

    public void Dispose()
    {
        later?.Dispose();
        End();
    }

    /// <summary>Windows itself ends the model when Messiah ends, also when Messiah crashes.</summary>
    private void Tie(Process p)
    {
        job = CreateJobObject(0, null);
        var limits = new Limits { Flags = 0x2000 };
        if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<Limits>()) || !AssignProcessToJobObject(job, p.Handle))
            throw new InvalidOperationException(Lang.T("Моделът не се зареди."));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinSet, MaxSet;
        public uint Active;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateJobObject(nint security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
