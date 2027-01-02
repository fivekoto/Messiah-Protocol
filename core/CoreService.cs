using System.Diagnostics;
using Microsoft.Extensions.Hosting;

namespace Messiah.Core;

/// <summary>The guard itself: ETW on its own thread, system watchers on a timer, heartbeat for "Messiah was stopped".</summary>
internal sealed class CoreService : BackgroundService
{
    private readonly Store store;
    private readonly SignalBus bus;
    private readonly Guard guard;
    private readonly EtwMonitor etw;
    internal EtwMonitor Etw => etw;
    private readonly List<Watcher> watchers;
    private readonly bool noEtw;
    private Config config;
    private DateTime configStamp;
    private readonly object configGate = new();
    private readonly Api api;
    private readonly Updater updater;
    private readonly DnsListener dns = new();
    internal Asks Asks { get; } = new();
    internal Peeks Peeks { get; }

    public Config Config => config;
    internal Api Api => api;
    internal SignalBus Bus => bus;
    internal Store Store => store;
    public bool EtwRunning { get; private set; }
    public DateTime StartedAt { get; } = DateTime.Now;

    private readonly RouterDoors doors;

    public CoreService(Options options)
    {
        noEtw = options.NoEtw;
        Paths.EnsureDataDir();
        config = Config.Load();
        configStamp = StampOf(Paths.ConfigFile);
        store = new Store(Paths.Database);
        bus = new SignalBus(store, () => config);
        guard = new Guard(() => config);
        etw = new EtwMonitor(bus, store, guard, () => config);
        AiTools.Mark(config.AiPrograms);
        dns.Asked = Asks.Heard;
        Peeks = new Peeks(store, bus, etw, () => config);
        dns.Peeked = Peeks.Heard;
        dns.IsBrowser = pid => etw.ImageOf(pid) is not { Length: > 0 } image || Traffic.Browses(image); // when unsure: yes
        watchers = new List<Watcher>
        {
            new AutorunWatcher(bus), new DefenderWatcher(bus), new FirewallWatcher(bus), new ProxyWatcher(bus),
            new DnsWatcher(bus), new HostsWatcher(bus), new ListenWatcher(bus), new CameraWatcher(bus) { Filmed = Peeks.Filmed },
            new GatewayWatcher(bus), new LanWatcher(bus), new WifiWatcher(bus), new RdpWatcher(bus), new DeviceWatcher(bus),
            new RootCertWatcher(bus), new ExtensionWatcher(bus),
        };
        updater = new Updater(bus, store, () => config);
        doors = new RouterDoors(bus, store);
        DeviceNames.Load(store);
        Presence.Load(store);
        FileCheck.Start(bus);
        api = new Api(this, store, bus, etw, watchers, updater);
    }

    private Task? lockRound;

    private void LockRound()
    {
        try
        {
            var notDone = SyncLocks();
            lockFailed.IntersectWith(notDone.Keys);
            foreach (var (path, why) in notDone)
                if (lockFailed.Add(path))
                    bus.Info(T($"Ключалката на {path} не се промени: {why}"));
        }
        catch (Exception ex) { bus.Info(ex.Message); }
    }

    private readonly Dictionary<string, LockWork> lockWorks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For the window: does what the settings say now, and then the rest, without making it wait.</summary>
    internal void StartLock(string path, bool on, Action<LockWork> then)
    {
        var work = new LockWork { Path = path, On = on };
        lock (lockWorks)
            lockWorks[path] = work;
        _ = Task.Run(() =>
        {
            try
            {
                work.Error = SyncLocks().GetValueOrDefault(path);
                work.Changed = true;
                then(work);
            }
            catch (Exception ex) { work.Error = ex.Message; }
            finally { work.Done = true; }
        });
    }

    /// <summary>How far the lock of a folder is, and what came of it. The result is told once.</summary>
    internal object LockState(string path)
    {
        LockWork? asked;
        lock (lockWorks)
            if (lockWorks.TryGetValue(path, out asked) && asked.Done)
                lockWorks.Remove(path);
        var now = FolderLock.Now is { } n && n.Path.Equals(path, StringComparison.OrdinalIgnoreCase) ? n : null;
        return new { Working = asked is { Done: false } || now != null, On = now?.On ?? asked?.On ?? false, Percent = now != null ? now.Percent : asked is { Changed: true } ? 99 : null,
            Error = asked is { Done: true } ? asked.Error : null, StillOpen = asked is { Done: true } ? asked.StillOpen : 0 };
    }

    private readonly HashSet<string> lockFailed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Locks and unlocks the folders as the settings say; the ones it could not, with the reason.</summary>
    internal Dictionary<string, string> SyncLocks() => FolderLock.Sync(() => config, ChangeConfig, g => bus.Raise(new Signal
    {
        Kind = "rule-off", Severity = Severity.Yellow, Title = T($"Папката {People.Short(g.Path)} вече не е заключена"),
        What = T($"Някой с права на администратор отключи {g.Path}, без да мине през Messiah. Така става и когато я отвориш в Explorer и натиснеш „Продължи“."),
        Why = T("Messiah не я заключва пак сама, за да не ти пречи. Папката остава защитена с аларма."),
        Todo = T("Ако си бил ти, всичко е наред. Ако не, виж кои програми работят сега и заключи папката отново."),
        Key = $"rule-off|lock|{g.Path.ToLowerInvariant()}|{DateTime.Now:O}",
    }));

    /// <summary>A change from the window: written to config.json and in effect at once.</summary>
    public void ChangeConfig(Action<Config> change)
    {
        lock (configGate)
        {
            var next = Config.Load();
            change(next);
            next.Save();
            configStamp = StampOf(Paths.ConfigFile);
            config = next;
            TellAi();
            guard.PlantBait();
            CheckRulesOff();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        Lang.Default = store.GetState("lang") ?? Lang.OfWindows;
        bus.Info(T($"Messiah.Core {typeof(CoreService).Assembly.GetName().Version} · данни {Paths.DataDir}") +
                 (bus.Learning ? T($" · учи кое е нормално ({config.LearningDays} дни от инсталирането)") : ""));
        bus.Upgrade.Begin(Environment.OSVersion.Version.Build, DateTime.Now);
        if (store.DropBroadNormals() is > 0 and var dropped)
            bus.Info(T($"„Това е нормално“ вече важи за отделен скрипт или папка: махнати са {dropped} стари записа, които важаха за цяла програма."));
        // One that fails (also for lack of memory, right after a crash) must not keep the guard from starting.
        Steady.Try("last-stop", CheckLastStop, bus.Info);
        Steady.Try("rules-off", CheckRulesOff, bus.Info);
        Steady.Try("installed", Setup.RegisterIfInstalled, bus.Info);
        Steady.Try("clean-stop", () => store.SetState("cleanStop", "0"), bus.Info);
        Steady.Try("bait", guard.PlantBait, bus.Info);

        Thread? etwThread = null;
        if (!noEtw)
        {
            etwThread = Steady.Start("ETW", () => Steady.Loop("ETW", TimeSpan.FromSeconds(5), () => RunEtw(stop), stop, bus.Info), stop, bus.Info);
            Steady.Start("DNS", () => Steady.Loop("DNS", TimeSpan.FromSeconds(30), () => RunDns(stop), stop, bus.Info), stop, bus.Info);
        }

        // The channel to the window: opened again if it breaks.
        async Task Serving()
        {
            while (!stop.IsCancellationRequested)
                try { await api.Serve(stop); }
                catch (Exception ex)
                {
                    bus.Info(ex.Message);
                    await Task.Delay(2000, stop).ContinueWith(_ => { });
                }
        }
        var serving = Serving();

        void Round()
        {
            if (bus.Upgrade.Summary(DateTime.Now) is { } upgraded)
                bus.Raise(upgraded);
            etw.FlushUdp();
            UsbDrives.Refresh();
            if (lockRound is not { IsCompleted: false }) // a big folder takes a minute: the guard goes on meanwhile
                lockRound = Task.Run(LockRound);
            guard.HoldBait();
            etw.CheckUsb(DateTime.Now);
            if (silence.Look(etw.FileEvents, EtwRunning, Environment.TickCount64))
            {
                WatchingStopped(couldNotStart: null, silent: true);
                etw.Stop(); // RunEtw starts it again
            }
            updater.Tick();
            BadList.Tick(config);
            Owners.Tick(config);
            Sites.Tick(config, store, bus);
            Mails.Tick(config, bus);
            Provider.Tick(config);
            doors.Tick(config, DateTime.Now);
            etw.Activity.Save(store);
            try
            {
                etw.Traffic.Save(store);
            Asks.Save(store, etw.ImageOf);
            Peeks.Save();
            etw.Work.Save(store);
            etw.Visits.Save(store);
                if (Cleaning.Tick(store, DateTime.Now) is { } gone && gone != default)
                    bus.Info(T($"Почистено старо: сигнали {gone.Signals}, истории {gone.Stories}, трафик {gone.Traffic}, дневници {gone.Logs}"));
            }
            catch (Exception ex)
            {
                bus.Info(T("Записите не бяха почистени или запазени: ") + ex.Message);
            }
        }

        var lastStats = Stopwatch.StartNew();
        var cpu = TimeSpan.Zero;
        Steady.Try("stats", () => cpu = Process.GetCurrentProcess().TotalProcessorTime, bus.Info);
        void Stats()
        {
            if (lastStats.Elapsed > TimeSpan.FromMinutes(5))
            {
                var now = Process.GetCurrentProcess().TotalProcessorTime;
                var pct = (now - cpu).TotalMilliseconds / lastStats.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
                var (live, kept) = etw.Counts();
                bus.Info(T($"Работи · процесор {pct:0.00}% · памет {Process.GetCurrentProcess().WorkingSet64 / 1048576} MB · ") +
                         T($"събития: файлове {etw.FileEvents}, мрежа {etw.NetEvents}, процеси {etw.ProcEvents}, имена {dns.Answers} · изгубени {etw.Lost} · процеси {live}+{kept}"));
                cpu = now;
                lastStats.Restart();
            }
        }

        while (!stop.IsCancellationRequested)
        {
            // Each on its own: one that fails for lack of memory must not take the others, or the guard, with it.
            Steady.Try("memory", LookAtMemory, bus.Info);
            Steady.Rest(stop);
            Steady.Try("config", ReloadConfig, bus.Info);
            if (!Memory.NoneNow) // it may have ended again: a look cut short by lack of memory could take what it missed for gone
                foreach (var w in watchers)
                    Steady.Try(w.Name, () => w.Tick(store), bus.Info);
            Steady.Try("load", LookAtLoad, bus.Info);
            Steady.Try("heartbeat", () => store.SetState("heartbeat", DateTime.Now.ToString("O")), bus.Info);
            Steady.Try("round", Round, bus.Info);
            Steady.Try("stats", Stats, bus.Info);
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(2, config.WatchSeconds)), stop); }
            catch (TaskCanceledException) { break; }
        }

        guard.Baits.Dispose();
        etw.Stop();
        dns.Stop();
        etwThread?.Join(TimeSpan.FromSeconds(5));
        await serving.ContinueWith(_ => { });
        etw.SaveOpenStories();
        etw.Activity.Save(store, now: true);
        etw.Traffic.Save(store, now: true);
        etw.Load.Save(store);
        Asks.Save(store, etw.ImageOf, now: true);
        Peeks.Save(now: true);
        etw.Work.Save(store, now: true);
        etw.Visits.Save(store, now: true);
        store.SetState("cleanStop", "1");
        bus.Info(T("Messiah.Core спря нормално."));
    }

    /// <summary>Names of addresses from Windows' DNS client. If it fails, addresses are still shown, as numbers.</summary>
    private void RunDns(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                dns.Run();
            }
            catch (Exception ex)
            {
                bus.Info(T("Имената на адресите не се четат: ") + ex.Message + T(". Ново пускане след 30 s."));
            }
            if (!stop.IsCancellationRequested)
                stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
        }
    }

    private void RunEtw(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            string? error = null;
            var began = Environment.TickCount64;
            try
            {
                EtwRunning = true;
                etw.Run();
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            EtwRunning = false;
            // Stopping Messiah (or Windows) ends the events too: only when neither comes was it someone else.
            if (stop.IsCancellationRequested || stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
                return;
            bus.Info(T("ETW спря: ") + (error ?? "-") + T(". Ново пускане след 5 s."));
            WatchingStopped(couldNotStart: error != null && Environment.TickCount64 - began < 15_000 ? error : null, silent: false);
            var running = Process.GetProcesses().Select(p => { using (p) return p.Id; }).ToHashSet();
            etw.Gone(running.Contains);
        }
    }

    private readonly Silence silence = new();
    private readonly object lapseGate = new();
    private DateTime lapseAt;

    /// <summary>Windows' events stopped coming although Messiah runs. Said at most once an hour; every time is in the log.</summary>
    private void WatchingStopped(string? couldNotStart, bool silent)
    {
        lock (lapseGate)
        {
            if (DateTime.Now - lapseAt < TimeSpan.FromHours(1))
                return;
            lapseAt = DateTime.Now;
        }
        bus.Raise(Lapse(couldNotStart, silent));
    }

    internal static Signal Lapse(string? couldNotStart, bool silent) => new()
    {
        Kind = "messiah-stopped",
        Severity = couldNotStart != null ? Severity.Yellow : Severity.Red,
        Title = couldNotStart != null ? T("Наблюдението не може да започне") : T("Някой спря наблюдението на Messiah"),
        What = couldNotStart != null ? T($"Windows не пусна потока от събития: {couldNotStart}. Messiah опитва отново на всеки няколко секунди.")
            : silent ? T("Messiah работи, но повече от минута не получи нито едно събитие от Windows. Пускам наблюдението отново.")
            : T("Потокът от събития на Windows, през който Messiah следи програмите, беше спрян отвън. Пускам го отново след няколко секунди."),
        Why = couldNotStart != null ? T("Докато няма събития, Messiah не вижда какво правят програмите с файловете и мрежата.")
            : T("За това трябват права на администратор. Зловредните програми спират наблюдението, за да не се види какво правят; каквото е станало междувременно, не е записано."),
        Todo = couldNotStart != null ? T("Рестартирай компютъра. Ако се повтаря, виж дали друга програма за наблюдение не пречи.")
            : T("Ако не си го спрял ти (например с програма за диагностика), виж какво е тръгнало по това време и провери компютъра."),
        Key = "messiah-stopped|events|" + DateTime.Now.ToString("O"),
    };

    private readonly Memory memory = new();

    private void LookAtLoad()
    {
        if (etw.Load.Tick(store, etw.ImageOf, api.Away(), DateTime.Now, Environment.TickCount64) is { } signal)
            bus.Raise(signal);
    }

    private void LookAtMemory()
    {
        var now = Memory.Now();
        if (Memory.IsLow(now))
            store.SetState("memoryLow", DateTime.Now.ToString("O"));
        if (memory.Look(now))
            bus.Raise(Memory.Signal(now, Memory.Largest(etw.ImageOf, 5)));
    }

    /// <summary>Did the last stop come while memory was full? Then it was most likely a crash.</summary>
    internal static bool StoppedByMemory(string? lowAt, DateTime lastBeat, bool lowNow) =>
        lowNow || lowAt != null && DateTime.Parse(lowAt) is var low && low > lastBeat.AddMinutes(-2);

    /// <summary>Was Messiah stopped last time without saying goodbye? And was Windows running at that moment?</summary>
    private void CheckLastStop()
    {
        var clean = store.GetState("cleanStop");
        var beat = store.GetState("heartbeat");
        if (clean != "0" || beat == null)
            return;
        var lastBeat = DateTime.Parse(beat);
        var bootedAt = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        var windowsWasRunning = lastBeat > bootedAt;
        var full = windowsWasRunning && StoppedByMemory(store.GetState("memoryLow"), lastBeat, Memory.LowNow);
        bus.Raise(new Signal
        {
            Kind = "messiah-stopped",
            Severity = full ? Severity.Yellow : windowsWasRunning ? Severity.Red : Severity.Gray,
            Title = full ? T("Messiah спря, защото паметта свърши") : windowsWasRunning ? T("Messiah беше спрян") : T("Messiah не спря нормално при последното изключване"),
            What = windowsWasRunning
                ? T($"Пазачът спря около {lastBeat:dd.MM HH:mm}, докато Windows работеше, без нормално спиране.")
                : T($"Последният знак от пазача е в {lastBeat:dd.MM HH:mm}; после компютърът е бил изключен или рестартиран."),
            Why = full ? T("По това време паметта на компютъра беше пълна. Тогава програмите се сриват. Windows пусна Messiah отново.")
                : windowsWasRunning
                ? T("Зловредните програми често спират защитата, преди да действат.")
                : T("Обикновено е спиране на тока, срив или принудително изключване."),
            Todo = full ? T("Затвори програми, които не ползваш. Ако се случва без много отворени програми, виж сигналите около този час.")
                : windowsWasRunning
                ? T("Ако не си го спрял ти, виж сигналите отпреди и след този час.")
                : T("Нищо, ако помниш изключването."),
            Key = "messiah-stopped|" + lastBeat.ToString("O"),
        });
    }

    /// <summary>A rule turned off is said once, also when it was turned off while Messiah was not running.</summary>
    private void CheckRulesOff()
    {
        var now = config.RulesOff.Where(k => Catalog.Find(k)?.CanTurnOff == true).Distinct().OrderBy(k => k).ToList();
        var before = (store.GetState("rulesOff") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var kind in now.Except(before))
        {
            var rule = Catalog.Find(kind)!;
            bus.Raise(new Signal
            {
                Kind = "rule-off", Severity = Severity.Yellow,
                Title = T($"Правилото „{rule.Name}“ е изключено"),
                What = T($"Messiah вече не следи: {rule.Meaning}"),
                Why = T("Изключено правило не вдига сигнали. Зловредна програма с права на администратор също може да го изключи."),
                Todo = T("Ако ти си го изключил, всичко е наред. Ако не — включи го отново от настройките."),
                Key = $"rule-off|{kind}|{DateTime.Now:O}",
            });
        }
        foreach (var kind in before.Except(now))
            bus.Info(T($"Правилото „{Catalog.Find(kind)?.Name ?? kind}“ е включено отново."));
        store.SetState("rulesOff", string.Join(",", now));
    }

    private void ReloadConfig()
    {
        lock (configGate)
            ReloadConfigLocked();
    }

    private void ReloadConfigLocked()
    {
        var stamp = StampOf(Paths.ConfigFile);
        if (stamp == configStamp)
            return;
        configStamp = stamp;
        config = Config.Load();
        TellAi();
        guard.PlantBait();
        bus.Info(T("Настройките са презаредени."));
        CheckRulesOff();
    }

    private void TellAi()
    {
        AiTools.Mark(config.AiPrograms);
        etw.TellAiAgain();
    }

    private static DateTime StampOf(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

    public override void Dispose()
    {
        etw.Dispose();
        store.Dispose();
        base.Dispose();
    }
}
