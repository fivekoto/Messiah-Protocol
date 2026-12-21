using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// What Windows does on its own, hour by hour: updates, Defender, indexing, sharing updates on the network,
/// reports to Microsoft, maintenance, and the updaters and background parts of Microsoft's programs. Counted from
/// the events the guard already sees (a program started, sent, read your files), so it costs a few counters.
/// Kept for two days; written to the database every ten minutes so a restart does not lose the day.
/// </summary>
internal sealed class WindowsActivity
{
    public sealed record Kind(string Id, string[] Names, string[] Services, string[] Folders);

    /// <summary>Which programs belong to which activity. svchost.exe is known by the service in its command line.</summary>
    public static readonly Kind[] Kinds =
    {
        new("update", new[] { "wuauclt.exe", "wuaucltcore.exe", "UsoClient.exe", "MoUsoCoreWorker.exe", "TiWorker.exe", "TrustedInstaller.exe",
            "SetupHost.exe", "SetupPrep.exe", "SetupPlatform.exe", "WindowsUpdateBox.exe", "DismHost.exe", "MusNotification.exe",
            "MusNotificationUx.exe", "sihclient.exe", "WaaSMedicAgent.exe", "UpdateAssistant.exe" },
            new[] { "wuauserv", "UsoSvc", "WaaSMedicSvc", "BITS", "TrustedInstaller" }, Array.Empty<string>()),
        new("defender", new[] { "MsMpEng.exe", "MpCmdRun.exe", "MpDefenderCoreService.exe", "NisSrv.exe", "SecurityHealthService.exe",
            "SecurityHealthHost.exe", "MpCopyAccelerator.exe", "smartscreen.exe", "MRT.exe", "SenseCE.exe", "MsSense.exe" },
            new[] { "WinDefend", "WdNisSvc", "SecurityHealthService" }, new[] { @"\Windows Defender\" }),
        new("search", new[] { "SearchIndexer.exe", "SearchProtocolHost.exe", "SearchFilterHost.exe", "SearchHost.exe" },
            new[] { "WSearch" }, Array.Empty<string>()),
        new("delivery", Array.Empty<string>(), new[] { "DoSvc" }, Array.Empty<string>()),
        new("telemetry", new[] { "CompatTelRunner.exe", "DeviceCensus.exe", "WerFault.exe", "wermgr.exe", "WerFaultSecure.exe",
            "DiagTrackRunner.exe", "aitstatic.exe" },
            new[] { "DiagTrack", "dmwappushservice", "WerSvc" }, Array.Empty<string>()),
        new("maintenance", new[] { "defrag.exe", "cleanmgr.exe", "dfrgui.exe", "MSchedExe.exe", "tzsync.exe", "sdiagnhost.exe",
            "DiskSnapshot.exe", "srtasks.exe", "rundll32.exe" },
            new[] { "defragsvc", "Schedule", "SysMain", "TimeBrokerSvc" }, Array.Empty<string>()),
        new("store", new[] { "WindowsPackageManagerServer.exe", "BackgroundDownload.exe", "AppInstaller.exe", "WinStore.App.exe" },
            new[] { "InstallService", "ClipSVC", "AppXSvc", "wlidsvc" }, Array.Empty<string>()),
        new("microsoft", new[] { "MicrosoftEdgeUpdate.exe", "OneDrive.exe", "OneDriveStandaloneUpdater.exe", "FileCoAuth.exe",
            "Widgets.exe", "WidgetService.exe", "PhoneExperienceHost.exe", "CrossDeviceService.exe", "msedgewebview2.exe",
            "ms-teamsupdate.exe", "Copilot.exe", "MicrosoftStartFeedProvider.exe", "HxTsr.exe" },
            new[] { "edgeupdate", "edgeupdatem", "MicrosoftEdgeElevationService", "OneSyncSvc" }, Array.Empty<string>()),
    };

    private sealed class Hour
    {
        public int Starts { get; set; }
        public long Sent { get; set; }
        public long SentHome { get; set; }
        public int Reads { get; set; }
        public Dictionary<string, long> To { get; set; } = new();
        public Dictionary<string, int> Programs { get; set; } = new();
    }

    // activity → hour (local time, "yyyy-MM-ddTHH") → counts
    private Dictionary<string, Dictionary<string, Hour>> hours = new();
    private readonly object gate = new();
    private DateTime savedAt = DateTime.UtcNow;
    private bool dirty;

    public WindowsActivity(Store store)
    {
        try
        {
            if (store.GetState("windowsActivity") is { } json)
                hours = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Hour>>>(json) ?? new();
        }
        catch { hours = new(); }
    }

    /// <summary>Which activity a process belongs to ("" for none). Worked out once per process.</summary>
    public static string Of(Proc p)
    {
        if (p.Activity != null)
            return p.Activity;
        var name = p.Name;
        var found = "";
        if (name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
        {
            var service = ServiceOf(p.CommandLine);
            if (service != null)
                found = Kinds.FirstOrDefault(k => k.Services.Contains(service, StringComparer.OrdinalIgnoreCase))?.Id ?? "";
        }
        else if (name.Equals("msedge.exe", StringComparison.OrdinalIgnoreCase))
        {
            // Edge started by Windows with no window: Startup boost or "keep running in the background".
            var top = p;
            while (top.Parent != null && top.Parent.Name.Equals("msedge.exe", StringComparison.OrdinalIgnoreCase))
                top = top.Parent;
            if (top.CommandLine.Contains("--no-startup-window", StringComparison.OrdinalIgnoreCase))
                found = "microsoft";
        }
        else if (name.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase))
        {
            // Only Windows' own maintenance jobs, started by the task scheduler; rundll32 from anywhere else is not Windows at work.
            found = p.Parent?.Name.Equals("taskhostw.exe", StringComparison.OrdinalIgnoreCase) == true ||
                    p.Parent?.Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) == true ? "maintenance" : "";
        }
        else
        {
            var kind = Kinds.FirstOrDefault(k => k.Names.Contains(name, StringComparer.OrdinalIgnoreCase)) ??
                       Kinds.FirstOrDefault(k => k.Folders.Any(f => p.Image.Contains(f, StringComparison.OrdinalIgnoreCase)));
            // A name alone is easy to borrow: the program must also live where Windows or Microsoft put it.
            if (kind != null && (Rules.IsWindows(p.Image) || Rules.IsWindowsSetup(p.Image) || p.Image.Contains(@"\Microsoft", StringComparison.OrdinalIgnoreCase)
                                 || !p.Image.Contains('\\')))
                found = kind.Id;
        }
        p.Activity = found;
        return found;
    }

    private static string? ServiceOf(string command)
    {
        var at = command.IndexOf(" -s ", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return null;
        var rest = command[(at + 4)..].TrimStart();
        var end = rest.IndexOf(' ');
        return end < 0 ? rest : rest[..end];
    }

    private Hour Bucket(string id)
    {
        var key = DateTime.Now.ToString("yyyy-MM-ddTHH");
        if (!hours.TryGetValue(id, out var byHour))
            hours[id] = byHour = new();
        if (!byHour.TryGetValue(key, out var h))
            byHour[key] = h = new Hour();
        dirty = true;
        return h;
    }

    public void Started(Proc p)
    {
        if (Of(p) is not { Length: > 0 } id)
            return;
        lock (gate)
        {
            var h = Bucket(id);
            h.Starts++;
            Count(h.Programs, p.Name);
        }
    }

    public void Sent(Proc p, string addr, int size, bool home)
    {
        if (Of(p) is not { Length: > 0 } id)
            return;
        lock (gate)
        {
            var h = Bucket(id);
            if (home)
                h.SentHome += size;
            else
            {
                h.Sent += size;
                // Few places per hour; a cap keeps a busy hour from growing without end.
                if (h.To.Count < 40 || h.To.ContainsKey(addr))
                    h.To[addr] = h.To.GetValueOrDefault(addr) + size;
            }
            Count(h.Programs, p.Name);
        }
    }

    public void Read(Proc p)
    {
        if (Of(p) is not { Length: > 0 } id)
            return;
        lock (gate)
        {
            var h = Bucket(id);
            h.Reads++;
            Count(h.Programs, p.Name);
        }
    }

    private static void Count(Dictionary<string, int> d, string name)
    {
        if (d.Count < 20 || d.ContainsKey(name))
            d[name] = d.GetValueOrDefault(name) + 1;
    }

    /// <summary>Forgets what is older than two days and writes the rest down every ten minutes.</summary>
    public void Save(Store store, bool now = false)
    {
        if (!now && DateTime.UtcNow - savedAt < TimeSpan.FromMinutes(10))
            return;
        string json;
        lock (gate)
        {
            if (!dirty && !now)
                return;
            var oldest = DateTime.Now.AddHours(-48).ToString("yyyy-MM-ddTHH");
            foreach (var byHour in hours.Values)
                foreach (var old in byHour.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList())
                    byHour.Remove(old);
            json = JsonSerializer.Serialize(hours);
            dirty = false;
        }
        savedAt = DateTime.UtcNow;
        store.SetState("windowsActivity", json);
    }

    /// <summary>The last 24 hours for the window: each activity with a count per hour, totals, where it sent and which programs.</summary>
    public object Day(Store store)
    {
        var now = DateTime.Now;
        var keys = Enumerable.Range(0, 24).Select(i => now.AddHours(i - 23).ToString("yyyy-MM-ddTHH")).ToList();
        var since = now.AddHours(-24);
        var signals = store.SignalsSince(since);
        var list = new List<object>();
        lock (gate)
        {
            foreach (var kind in Kinds)
            {
                hours.TryGetValue(kind.Id, out var byHour);
                byHour ??= new();
                var day = keys.Select(k => byHour.GetValueOrDefault(k)).ToList();
                var to = day.Where(h => h != null).SelectMany(h => h!.To)
                    .GroupBy(kv => Names.Of(kv.Key) is { } n ? Site(n) : kv.Key)
                    .Select(g => new { Where = g.Key, Bytes = g.Sum(kv => kv.Value) })
                    .OrderByDescending(x => x.Bytes).Take(6).ToList();
                var programs = day.Where(h => h != null).SelectMany(h => h!.Programs)
                    .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Sum(kv => kv.Value))
                    .Select(g => g.Key).Take(8).ToList();
                var raised = signals.Count(s => s["process"] is string pr && programs.Contains(pr, StringComparer.OrdinalIgnoreCase));
                list.Add(new
                {
                    kind.Id,
                    Hours = keys.Select((k, i) => new
                    {
                        Hour = k + ":00",
                        Starts = day[i]?.Starts ?? 0, Sent = day[i]?.Sent ?? 0, SentHome = day[i]?.SentHome ?? 0, Reads = day[i]?.Reads ?? 0,
                    }),
                    Starts = day.Sum(h => h?.Starts ?? 0),
                    Sent = day.Sum(h => h?.Sent ?? 0),
                    SentHome = day.Sum(h => h?.SentHome ?? 0),
                    Reads = day.Sum(h => h?.Reads ?? 0),
                    To = to, Programs = programs, Signals = raised,
                });
            }
        }
        return new { From = keys[0] + ":00", Activities = list };
    }

    /// <summary>"au.download.windowsupdate.com" → "windowsupdate.com": the site, not every server of it.</summary>
    private static string Site(string host)
    {
        var parts = host.Split('.');
        return parts.Length <= 2 ? host : string.Join('.', parts[^2..]);
    }
}
