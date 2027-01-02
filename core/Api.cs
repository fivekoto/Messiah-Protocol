using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Messiah.Core;

/// <summary>
/// The window talks to the guard through a local pipe. Only the Messiah window installed in Program Files
/// (which only administrators can replace) is answered; every other program is turned away.
/// </summary>
internal sealed class Api
{
    public const string PipeName = "Messiah.Core";
    private static readonly string ConfirmExe = Path.Combine(Updater.InstallDir, @"Core\Messiah.Core.exe");
    public static readonly string WindowExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Messiah\Messiah.exe");

    private readonly CoreService core;
    private readonly Store store;
    private readonly Jobs jobs;
    private readonly SignalBus bus;
    private readonly EtwMonitor etw;
    private readonly IReadOnlyList<Watcher> watchers;
    private readonly Updater updater;
    private readonly Dictionary<string, Func<JsonObject, object?>> ops;
    private readonly Confirm confirm;
    private DateTime idleAt = DateTime.MinValue;
    private TimeSpan idle;
    private bool fullScreen;

    /// <summary>Nobody at the computer, from what the window says about mouse, keyboard and the full screen.</summary>
    internal bool Away() => Load.IsAway(etw.Idle(), fullScreen, Load.SomebodySignedIn);

    public Api(CoreService core, Store store, SignalBus bus, EtwMonitor etw, IReadOnlyList<Watcher> watchers, Updater updater)
    {
        this.updater = updater;
        confirm = new Confirm(store, () => core.Config);
        this.core = core;
        this.store = store;
        this.bus = bus;
        this.etw = etw;
        this.watchers = watchers;
        jobs = new Jobs(store);
        etw.Idle = () => DateTime.Now - idleAt < TimeSpan.FromMinutes(2) ? idle + (DateTime.Now - idleAt) : null;
        ops = new()
        {
            ["status"] = Status,
            ["signals"] = a =>
            {
                var found = store.Signals(Long(a, "before"), Long(a, "after"), (int)Long(a, "limit", 100), (int)Long(a, "min"), Bool(a, "learned"), Opt(a, "until"));
                foreach (var s in found)
                    s["popup"] = Notify.When(core.Config, s["kind"] as string ?? "", (long)s["severity"]!);
                return Shown(jobs.Mark(found));
            },
            ["search"] = a =>
            {
                var q = Str(a, "q").Trim();
                if (q.Length < 2)
                    throw new ArgumentException(T("Напиши поне 2 знака."));
                var found = store.Search(q);
                Shown((List<Dictionary<string, object?>>)found["signals"]!);
                found["q"] = q;
                found["now"] = etw.Search(q);
                return found;
            },
            ["signal"] = a => Shown(store.SignalById(Long(a, "id"))),
            ["report"] = a => Report.Build(store, (int)Long(a, "hours", 12)),
            ["ack"] = a =>
            {
                if (a["ids"] is JsonArray ids)
                    store.AckAll(ids.Select(i => i!.GetValue<long>()));
                else if (Long(a, "id") is > 0 and var id)
                    jobs.Seen(id);
                else
                    store.Ack(0);
                return true;
            },
            ["normal"] = a => store.MarkSignalNormal(Long(a, "id")),
            ["normalList"] = _ => store.NormalList(),
            ["unnormal"] = a =>
            {
                // One key, or several at once (a whole group from the Normal tab).
                if (a["keys"] is JsonArray keys)
                    foreach (var k in keys)
                        store.NormalRemove(k!.GetValue<string>());
                else
                    store.NormalRemove(Str(a, "key"));
                return true;
            },
            ["programs"] = _ => etw.Programs(),
            ["live"] = a => Picture.Now(etw, store, jobs, Bool(a, "full")),
            ["hours"] = _ => Picture.Hours(etw, store, DateTime.Now),
            ["hour"] = a => Shown(store.SignalsOfHour(DateTime.Today.AddHours(Math.Clamp(Long(a, "hour"), 0, 23)))),
            ["waiting"] = a => store.RecentFor(Keys(a), Picture.SeenSince(DateTime.Now)),
            ["ackProgram"] = a => store.AckFor(Keys(a), Long(a, "upTo")),
            ["dayOf"] = a => Picture.DayOf(store, DateTime.Today, Str(a, "key")),
            ["ackDay"] = a => Picture.AckDay(store, DateTime.Today, Str(a, "key"), Long(a, "upTo")),
            ["touched"] = a => etw.Touched(Str(a, "id") ?? ""),
            ["things"] = a => Picture.Things(etw, store, core.Config, (int)Long(a, "days", 1), (int)Math.Clamp(Long(a, "ago"), 0, Traffic.KeepSlotDays), (int)Math.Clamp(Long(a, "until", -1), -1, 300)),
            ["traffic"] = a => etw.Traffic.View(store, (int)Math.Clamp(Long(a, "days", 7), 1, 366), Opt(a, "program"), Opt(a, "only")),
            ["load"] = a => etw.Load.View(store, (int)Math.Clamp(Long(a, "days", 1), 0, Load.KeepDays)),
            ["loadOf"] = a => etw.Load.Of(store, (int)Math.Clamp(Long(a, "days", 1), 1, Load.KeepDays), Str(a, "program")),
            ["times"] = a => etw.Traffic.Day(store, DateTime.Today.AddDays(-Math.Clamp(Long(a, "ago"), 0, Traffic.KeepSlotDays))),
            ["replay"] = a => store.Replay(Long(a, "id")),
            ["talks"] = a => etw.Traffic.With(store, (int)Math.Clamp(Long(a, "days", 1), 1, 366), Keys(a), core.Config.AddressLists),
            ["companies"] = a => etw.Traffic.Companies(store, (int)Math.Clamp(Long(a, "days", 1), 1, 366), core.Config.AddressLists),
            ["peeks"] = a => core.Peeks.View(Keys(a)),
            ["asks"] = a => core.Asks.View(store, etw.ImageOf, Keys(a)),
            ["aiTools"] = a => etw.Work.View(store, (int)Math.Clamp(Long(a, "days", 7), 1, 366), core.Config),
            ["aiTools.may"] = a =>
            {
                var key = AiKey(a);
                return new { May = key != null, Marked = key != null && core.Config.AiPrograms.Contains(key), Script = key?.StartsWith(AiTools.ScriptPrefix) == true ? AiTools.ById(key).Name : null };
            },
            ["aiTools.mark"] = a =>
            {
                var program = Bool(a, "on") ? AiKey(a) ?? throw new ArgumentException(T("Тази програма не може да се отбележи като ИИ инструмент.")) : AiKey(a) ?? Str(a, "image");
                core.ChangeConfig(c =>
                {
                    c.AiPrograms.RemoveAll(p => p.Equals(program, StringComparison.OrdinalIgnoreCase));
                    c.AiNot.Remove(program);
                    if (Bool(a, "on"))
                        c.AiPrograms.Add(program);
                });
                return true;
            },
            ["aiTools.not"] = a => { var program = Rules.Stable(Str(a, "image")); core.ChangeConfig(c => { if (!c.AiNot.Contains(program)) c.AiNot.Add(program); }); return true; },
            ["talks.set"] = a => { core.ChangeConfig(c => c.AddressLists = Bool(a, "on")); return true; },
            ["story"] = a => (object?)etw.Story((int)Long(a, "pid"), a["start"]?.GetValue<string>()) ?? store.StoriesFor(Str(a, "image"), 5),
            ["devices"] = _ => Devices(),
            ["nameDevice"] = a =>
            {
                var mac = Str(a, "mac");
                if (!System.Text.RegularExpressions.Regex.IsMatch(mac, "^([0-9A-Fa-f]{2}-){5}[0-9A-Fa-f]{2}$"))
                    throw new ArgumentException(T("Грешен адрес на устройство."));
                DeviceNames.Give(mac, Opt(a, "name"));
                return true;
            },
            ["startup"] = _ => Startup.List(store, watchers),
            ["startup.seen"] = _ => Startup.Seen(store),
            ["startup.off"] = a => NoStart.DoEntry(Str(a, "key"), store, bus),
            ["windows.day"] = _ => etw.Activity.Day(store),
            ["rules"] = _ => Catalog.All.Select(r => new { r.Kind, r.Group, r.Name, r.Meaning, r.CanTurnOff, On = !core.Config.IsOff(r.Kind) }),
            ["setRule"] = SetRule,
            ["notify"] = _ => new
            {
                Mode = Notify.Mode(core.Config),
                Week = Notify.Count(core.Config, store.ForNotify(DateTime.Now.AddDays(-7))),
                Rules = Catalog.All.Select(r => new { r.Kind, r.Group, r.Name, r.Meaning, On = !core.Config.IsOff(r.Kind), Choice = Notify.Choice(core.Config, r.Kind), Locked = Notify.Locked(r.Kind) }),
            },
            ["setNotify"] = a => SetNotify("setNotify", Str(a, "value"), "", Notify.Modes),
            ["setNotifyRule"] = a => SetNotify("setNotifyRule", Str(a, "value"), Str(a, "kind"), new[] { "template", "always", "never" }),
            ["guards"] = _ => core.Config.Guards,
            ["guardNames"] = a => etw.Visits.Names(Str(a, "path")),
            ["guardVisits"] = a => { etw.Visits.Save(store, now: true); return GuardVisits.View(store, (int)Long(a, "days", 7)); },
            ["addGuard"] = AddGuard,
            ["removeGuard"] = RemoveGuard,
            ["pauseGuard"] = PauseGuard,
            ["allowGuard"] = AllowGuard,
            ["disallowGuard"] = a => { core.ChangeConfig(c => c.Guards.Where(g => Same(g.Path, Str(a, "path"))).ToList().ForEach(g => g.Allow.RemoveAll(x => Same(x, Str(a, "image"))))); return true; },
            ["setGuardKill"] = SetGuardKill,
            ["lockGuard"] = LockGuard,
            ["lockState"] = a => core.LockState(Str(a, "path")),
            ["kill"] = a => Reactions.Kill((int)Long(a, "pid"), store, bus),
            ["block"] = a => Reactions.Block(Str(a, "image"), store, bus),
            ["unblock"] = a => Reactions.Unblock(Long(a, "id"), store, bus),
            ["noStart"] = a => NoStart.Do(Long(a, "id"), store, bus),
            ["measures"] = a => store.Measures(Bool(a, "active")),
            // For the advisor: facts only, nothing here changes anything.
            ["aiSignal"] = AiSignal,
            ["know.overview"] = a => Know.Overview(store, core.Config, (int)Long(a, "hours", 24)),
            ["know.period"] = a => Know.Period(store, Know.Moment(Str(a, "from")), Opt(a, "to") is { } to ? Know.Moment(to) : DateTime.Now, (int)Long(a, "min")),
            ["know.find"] = a => Know.Find(store, Str(a, "q")),
            ["know.traffic"] = a => { etw.Traffic.Save(store, now: true); return Know.Traffic(store, Opt(a, "program"), (int)Long(a, "days", 7)); },
            ["know.ask"] = a => { etw.Traffic.Save(store, now: true); return Know.Ask(store, core.Config, Str(a, "q"), (int)Long(a, "hours", 24), etw.Load); },
            ["know.folders"] = a => { etw.Visits.Save(store, now: true); return Know.Folders(store, core.Config, (int)Long(a, "days", 7)); },
            ["aiProgram"] = a => AiProgram(a["pid"] is JsonValue ? (int)Long(a, "pid") : 0, a["start"]?.GetValue<string>(), a["image"]?.GetValue<string>()),
            ["aiNormal"] = a => Str(a, "subject").Trim() is { Length: >= 3 } s ? store.Profile(s) : throw new ArgumentException(T("Твърде кратко.")),
            ["update.state"] = _ => updater.State(),
            ["mails"] = _ => Mails.State(),
            ["mails.check"] = a => Mails.Check(Str(a, "address"), Bool(a, "remember")),
            ["mails.forget"] = a => Mails.Forget(Str(a, "address")),
            ["sites"] = a => Sites.State(store, Bool(a, "load")),
            ["sites.find"] = a => Sites.Find(Str(a, "q")),
            ["sites.add"] = a => { Sites.Add(store, Str(a, "domain")); return Sites.State(store, true); },
            ["sites.remove"] = a => { Sites.Remove(store, Str(a, "domain")); return Sites.State(store, true); },
            ["sites.done"] = a => { Sites.Done(store, Str(a, "domain"), Bool(a, "on")); return Sites.State(store, true); },
            ["filecheck.state"] = _ => FileCheck.State(),
            ["filecheck.setKey"] = a => { FileCheck.SetKey(Opt(a, "key")); return FileCheck.State(); },
            ["filecheck.known"] = a => FileCheck.Known(core.Store, Str(a, "path")),
            ["filecheck.check"] = a => FileCheck.Now(Str(a, "path")),
            ["update.check"] = _ => updater.CheckNow(),
            ["update.opened"] = _ => updater.Opened(),
            ["update.install"] = _ => updater.Install(),
            ["update.setCheck"] = a => { core.ChangeConfig(c => c.UpdateCheck = Bool(a, "on")); return true; },
            ["idle"] = a => { idle = TimeSpan.FromSeconds(Long(a, "seconds")); fullScreen = Bool(a, "full"); idleAt = DateTime.Now; return true; },
        };
    }

    public object? Handle(string op, JsonObject args) =>
        ops.TryGetValue(op, out var handler) ? handler(args) : throw new InvalidOperationException(T("Непозната заявка: ") + op);

    /// <summary>The same answer as on the pipe, for the check before a release.</summary>
    public string Reply(string op, JsonObject args, string lang)
    {
        try { return JsonSerializer.Serialize(new { ok = true, data = Handle(op, args) }, Out(lang)); }
        catch (Exception ex) { return JsonSerializer.Serialize(new { ok = false, error = ex.Message }, Out(lang)); }
    }

    // --- Requests ---------------------------------------------------------------------------------

    private object Status(JsonObject _)
    {
        var left = jobs.Waiting();
        var installed = DateTime.TryParse(store.GetState("installedAt"), out var at) ? at : DateTime.Now;
        return new
        {
            Version = typeof(Api).Assembly.GetName().Version?.ToString(3),
            Red = left.Red, Yellow = left.Yellow, left.Usual, left.All, LastId = store.LastSignalId(),
            Learning = bus.Learning, Installed = installed.ToString("O"),
            LearningUntil = installed.AddDays(core.Config.LearningDays).ToString("O"),
            Watching = core.EtwRunning,
            Lost = etw.Lost,
            Events = etw.FileEvents + etw.NetEvents + etw.ProcEvents,
            Problems = watchers.Where(w => w.Error != null).Select(w => new { w.Name, w.Error }),
            RulesOff = core.Config.RulesOff.Count(k => Catalog.Find(k)?.CanTurnOff == true),
            Measures = store.Measures(true).Count,
            Guards = core.Config.Guards.Count,
            GuardsPaused = core.Config.Guards.Count(g => g.Paused),
            Since = core.StartedAt.ToString("O"),
            Update = updater.Available,
            Notify = Notify.Mode(core.Config),
            FileCheck = FileCheck.HasKey && !core.Config.IsOff("known-bad-file"),
        };
    }

    private object? AiSignal(JsonObject a)
    {
        if (Shown(store.SignalById(Long(a, "id"))) is not { } s)
            return null;
        var kind = s["kind"] as string ?? "";
        var image = s["image"] as string ?? "";
        var rule = Catalog.Find(kind);
        return new Dictionary<string, object?>
        {
            ["signal"] = s,
            ["rule"] = rule == null ? null : new { rule.Name, rule.Meaning },
            ["normal"] = s["key"] is string k && store.IsNormal(k),
            ["around"] = Know.Around(store, s),
            ["program"] = image.Length > 0 ? AiProgram(s["pid"] is long pid ? (int)pid : 0, null, image) : null,
        };
    }

    private object AiProgram(int pid, string? start, string? image)
    {
        var story = pid > 0 ? etw.Story(pid, start) : null;
        image ??= story?["image"] as string;
        return new Dictionary<string, object?>
        {
            ["story"] = story,
            ["earlier"] = story == null && !string.IsNullOrEmpty(image) ? store.StoriesFor(image, 3) : null,
            ["here"] = string.IsNullOrEmpty(image) ? null : store.Profile(image),
        };
    }

    private object SetRule(JsonObject a)
    {
        var kind = Str(a, "kind");
        if (Catalog.Find(kind) is not { CanTurnOff: true })
            throw new InvalidOperationException(T("Това правило не може да се изключва."));
        var on = Bool(a, "on");
        core.ChangeConfig(c =>
        {
            c.RulesOff.RemoveAll(k => k == kind);
            if (!on) c.RulesOff.Add(kind);
        });
        return true;
    }

    private object SetNotify(string op, string value, string kind, string[] allowed)
    {
        if (!allowed.Contains(value))
            throw new ArgumentException(T("Няма такъв избор за известията."));
        if (op == "setNotifyRule" && (Catalog.Find(kind) == null || Notify.Locked(kind)))
            throw new InvalidOperationException(T("Известията за това правило не могат да се променят."));
        var weaker = Notify.Weaker(core.Config, op, value, kind);
        core.ChangeConfig(c => Notify.Change(c, op, value, kind));
        if (weaker)
            bus.Raise(new Signal
            {
                Kind = "rule-off", Severity = Severity.Gray, Learnable = false,
                Title = T("Известията са намалени"),
                What = kind.Length > 0 ? T($"За правилото „{Catalog.Find(kind)!.Name}“ вече ще изскачат по-малко известия.") : T("Избран е шаблон, при който изскачат по-малко известия."),
                Why = T("Сигналите продължават да се записват, само не изскачат на екрана. Промяната е потвърдена с права на администратор."),
                Todo = T("Ако ти си го направил, всичко е наред. Ако не — върни известията от настройките."),
                Key = $"rule-off|notify|{DateTime.Now:O}",
            });
        return true;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>minutes &gt; 0: pause for that long; 0: until resumed; -1: resume now.</summary>
    private object PauseGuard(JsonObject a)
    {
        var path = Str(a, "path");
        var minutes = Long(a, "minutes");
        DateTime? until = minutes switch { < 0 => null, 0 => DateTime.MaxValue, _ => DateTime.Now.AddMinutes(Math.Min(minutes, 24 * 60)) };
        var found = false;
        core.ChangeConfig(c =>
        {
            foreach (var g in c.Guards.Where(g => Same(g.Path, path)))
            {
                g.PausedUntil = until;
                found = true;
            }
        });
        if (!found)
            throw new InvalidOperationException(T("Няма такава защитена папка."));
        if (core.Config.Guards.Any(g => Same(g.Path, path) && (g.Locked || g.Rights != null)))
            core.StartLock(path, on: until == null, _ => { });
        bus.Info(until == null ? T($"Защитената папка {path} пази отново.")
            : until == DateTime.MaxValue ? T($"Защитената папка {path} е на пауза, докато не я пуснеш отново.")
            : T($"Защитената папка {path} е на пауза до {until:HH:mm}."));
        return true;
    }

    /// <summary>Lets a program into a guarded folder: by its full path, or the program and folder of a guard signal.</summary>
    private object AllowGuard(JsonObject a)
    {
        string path, image;
        if (a["signal"] is JsonValue)
        {
            var s = store.SignalById(Long(a, "signal")) ?? throw new InvalidOperationException(T("Няма такъв сигнал."));
            var key = s["key"] as string ?? "";
            if (!(key.StartsWith("guard|") || key.StartsWith("bait|")))
                throw new InvalidOperationException(T("Това не е сигнал за защитена папка."));
            path = key[(key.LastIndexOf('|') + 1)..];
            image = s["image"] as string ?? "";
        }
        else
        {
            path = Str(a, "path");
            image = Str(a, "image");
        }
        if (!Path.IsPathFullyQualified(image) || !image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("Избери програма (.exe)."));
        var found = false;
        core.ChangeConfig(c =>
        {
            foreach (var g in c.Guards.Where(g => Same(g.Path, path)))
            {
                found = true;
                if (!g.Allows(image))
                    g.Allow.Add(image);
            }
        });
        if (!found)
            throw new InvalidOperationException(T("Тази папка вече не е защитена."));
        bus.Info(T($"{Path.GetFileName(image)} може да влиза в {path}."));
        return Path.GetFileName(image);
    }

    private object RemoveGuard(JsonObject a)
    {
        var path = Str(a, "path");
        void Remove()
        {
            var gone = 0;
            core.ChangeConfig(c => gone = c.Guards.RemoveAll(g => Same(g.Path, path)));
            if (gone > 0)
                Weaker(T($"Папката {path} вече не е защитена"), T("Програмите пак могат да влизат в нея, без Messiah да каже."), path);
        }
        if (!core.Config.Guards.Any(g => Same(g.Path, path) && (g.Locked || g.Rights != null)))
        {
            Remove();
            return true;
        }
        // Never forgotten while it is locked.
        if (!Directory.Exists(path) && !Directory.Exists(Path.GetPathRoot(path)))
            throw new InvalidOperationException(T("Папката е заключена, а дискът ѝ не е свързан. Свържи го и опитай пак."));
        SetLocked(path, false);
        core.StartLock(path, on: false, work =>
        {
            if (work.Error == null)
                Remove();
        });
        return true;
    }

    private void SetLocked(string path, bool locked) => core.ChangeConfig(c => c.Guards.Where(g => Same(g.Path, path)).ToList().ForEach(g =>
    {
        g.Locked = locked;
        if (locked)
            g.PausedUntil = null;
    }));

    /// <summary>Starts locking a guarded folder, or taking the lock off for good. How far it is: lockState.</summary>
    private object LockGuard(JsonObject a)
    {
        var path = Str(a, "path");
        var on = Bool(a, "on");
        if (!core.Config.Guards.Any(g => Same(g.Path, path)))
            throw new InvalidOperationException(T("Няма такава защитена папка."));
        if (on && FolderLock.WhyNot(path) is { } why)
            throw new InvalidOperationException(why);
        SetLocked(path, on);
        core.StartLock(path, on, work =>
        {
            if (work.Error != null && on)
            {
                SetLocked(path, false);
                core.SyncLocks();
            }
            if (work.Error != null)
                return;
            if (on)
                work.StillOpen = FolderLock.StillOpen(path);
            bus.Info(on ? T($"Папката {path} е заключена.") : T($"Папката {path} е отключена."));
        });
        return true;
    }

    private object SetGuardKill(JsonObject a)
    {
        var path = Str(a, "path");
        var kill = Bool(a, "kill");
        var changed = false;
        core.ChangeConfig(c =>
        {
            foreach (var g in c.Guards.Where(g => Same(g.Path, path) && g.Kill != kill))
            {
                g.Kill = kill;
                changed = true;
            }
        });
        if (changed && !kill)
            Weaker(T($"Програмите вече не се спират в {path}"), T("Messiah ще каже, ако програма влезе в папката, но няма да я спре."), path);
        return true;
    }

    private void Weaker(string title, string what, string path) => bus.Raise(new Signal
    {
        Kind = "rule-off", Severity = Severity.Yellow, Title = title, What = what,
        Why = T("Промяната е потвърдена с права на администратор. Зловредна програма, която ги има, също може да я направи."),
        Todo = T("Ако ти си го направил, всичко е наред. Ако не — върни защитата от настройките."),
        Key = $"rule-off|guard|{path.ToLowerInvariant()}|{DateTime.Now:O}",
    });

    private object AddGuard(JsonObject a)
    {
        var path = Path.GetFullPath(Str(a, "path")).TrimEnd('\\');
        if (path.Length < 4 || !Directory.Exists(path))
            throw new InvalidOperationException(T("Няма такава папка."));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || path.Length <= 3 ||
            People.Profiles.Any(p => p.Home.TrimEnd('\\').Equals(path, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(T("Тази папка е твърде голяма или е част от Windows. Избери по-конкретна папка."));
        core.ChangeConfig(c =>
        {
            if (!c.Guards.Any(g => g.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                c.Guards.Add(new GuardFolder { Path = path, Kill = Bool(a, "kill"), Canary = true });
        });
        return true;
    }

    private object Devices()
    {
        var now = JsonSerializer.Deserialize<Dictionary<string, string>>(store.GetState("look:lan") ?? "{}") ?? new();
        var routers = JsonSerializer.Deserialize<Dictionary<string, string>>(store.GetState("look:gateway") ?? "{}") ?? new();
        var since = store.SeenWith("lan|").ToDictionary(r => ((string)r["key"]!)[4..], r => (string?)r["since"]);
        var nets = now.Keys.Select(k => k[..k.LastIndexOf('|')]).Concat(routers.Keys.Where(k => k.StartsWith("router|")).Select(k => k.Split('|')[1])).Distinct().ToList();
        var list = new List<object>();
        // What was told about the network this month; the newest first.
        var told = store.SignalsAbout(DateTime.Today.AddDays(-30), new[] { "lan-device", "gateway", "wifi", "router-door" }).Where(s => (long)s["severity"]! > 0 && (long)s["learned"]! == 0).ToList();
        Presence.Sweep();
        var at = DateTime.Now;
        var here = Presence.Keys.Where(k => Presence.Here(k, at) && nets.Contains(k[..k.LastIndexOf('|')])).ToDictionary(k => k, k => Presence.Get(k)!.Ip);
        // Names of the devices here now: what is remembered at once, the rest is asked in the background.
        var looking = DeviceNames.Refresh(here
            .Select(kv => (kv.Key[(kv.Key.LastIndexOf('|') + 1)..], kv.Value))
            .Concat(routers.Where(kv => kv.Key.StartsWith("router|")).Select(kv => (kv.Value, kv.Key.Split('|')[2]))), watched: true);
        foreach (var key in since.Keys.Concat(here.Keys).Distinct())
        {
            var net = key[..key.LastIndexOf('|')];
            if (!nets.Contains(net))
                continue; // only the networks you are on now
            var mac = key[(key.LastIndexOf('|') + 1)..];
            var (name, how, model, kind, given) = DeviceNames.Get(mac);
            list.Add(new
            {
                Net = net, Mac = mac, Ip = here.GetValueOrDefault(key), Online = here.ContainsKey(key), Last = Presence.Get(key)?.At.ToString("O"),
                Maker = Oui.Maker(mac), Name = name, NameFrom = how, Model = model, Kind = kind, Given = given, Since = since.GetValueOrDefault(key),
                Normal = store.IsNormal("lan-device|" + key),
                New = told.Any(s => (string?)s["key"] == "lan-device|" + key && (long)s["acked"]! == 0),
            });
        }
        var gateways = routers.Where(kv => kv.Key.StartsWith("router|")).Select(kv =>
        {
            var p = kv.Key.Split('|');
            return new { Net = p[1], Ip = p[2], Mac = kv.Value, Maker = Oui.Maker(kv.Value), DeviceNames.Get(kv.Value).Model };
        });
        return new { Signals = told.Take(12), Networks = nets, Routers = gateways, Devices = list, Looking = looking || Presence.Looking, Searching = Presence.Looking,
            Usb = DeviceWatcher.Plugs(store).Values.OrderBy(p => p.Left != null).ThenByDescending(p => p.Last)
                .Select(p => new { p.Name, p.Kind, Here = p.Left == null, First = p.First.ToString("O"), Last = p.Last.ToString("O") }) };
    }

    private static long Long(JsonObject a, string name, long fallback = 0) =>
        a[name] is JsonValue v && v.TryGetValue<long>(out var n) ? n : fallback;
    private static bool Bool(JsonObject a, string name) => a[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    /// <summary>For arguments a window of an older version does not send.</summary>
    private static string? Opt(JsonObject a, string name) => a[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static string Str(JsonObject a, string name) =>
        a[name]?.GetValue<string>() ?? throw new ArgumentException(T($"Липсва „{name}“."));

    // --- The pipe ---------------------------------------------------------------------------------

    private static readonly JsonSerializerOptions OutBg = Options("bg"), OutEn = Options("en");
    private static JsonSerializerOptions Out(string lang) => lang == "en" ? OutEn : OutBg;

    private static JsonSerializerOptions Options(string lang)
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        Lang.AddTo(o, lang); // every text goes out in one language
        return o;
    }

    /// <summary>What marking this program as an AI tool would mark: the program, or for Python and Node only the script it runs. Null: cannot be.</summary>
    private string? AiKey(JsonObject a)
    {
        var image = Str(a, "image");
        if (AiTools.IsMarked(image) || AiWork.MayBeTool(image))
            return Rules.Stable(image);
        if (a["pid"] == null || etw.Find((int)Long(a, "pid")) is not { End: null } p || !p.Image.Equals(image, StringComparison.OrdinalIgnoreCase))
            return null;
        var script = AiTools.ScriptOf(p.Image, p.CommandLine, p.Folder);
        return script != null && (p.AiTool == null || p.AiTool == script) ? script : null;
    }

    private static HashSet<string> Keys(JsonObject a) =>
        (a["keys"] as JsonArray)?.Select(k => k!.GetValue<string>()).ToHashSet() ?? new();

    /// <summary>Marks the facts of signals, which are a JSON text, so that they are translated too.</summary>
    internal static List<Dictionary<string, object?>> Shown(List<Dictionary<string, object?>> signals)
    {
        signals.ForEach(s => Shown(s));
        return signals;
    }

    private static Dictionary<string, object?>? Shown(Dictionary<string, object?>? signal)
    {
        if (signal?["facts"] is string facts)
            signal["facts"] = new Lang.Facts(facts);
        return signal;
    }

    /// <summary>The window says its language with every request; one from before that speaks Bulgarian. The log follows it.</summary>
    private string Speaks(string? asked)
    {
        var lang = asked == "en" ? "en" : "bg";
        if (asked != null && Lang.Default != lang)
        {
            Lang.Default = lang;
            store.SetState("lang", lang);
        }
        return lang;
    }

    public async Task Serve(CancellationToken stop)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        // Nobody from the network.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));

        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 0, 0, security);
                await pipe.WaitForConnectionAsync(stop);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                bus.Info(T("Каналът към прозореца: ") + ex.Message);
                await Task.Delay(2000, stop).ContinueWith(_ => { });
                continue;
            }
            _ = Task.Run(() => Talk(pipe, stop), stop);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out int pid);

    private async Task Talk(NamedPipeServerStream pipe, CancellationToken stop)
    {
        await using var _ = pipe;
        var client = GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid) ? Native.ImagePath(pid) : "";
        // After an update the window that was running is renamed to Messiah.exe.old-<ticks> by the guard itself
        // (only administrators can write there); it keeps talking until it hands over to the new one.
        var renamed = client.StartsWith(WindowExe + ".old-", StringComparison.OrdinalIgnoreCase) && client[(WindowExe.Length + 5)..].All(char.IsAsciiDigit);
        // Started by the window as administrator, to confirm one change: Windows asked you first.
        var confirms = client.Equals(ConfirmExe, StringComparison.OrdinalIgnoreCase) && Native.Elevated(pid);
        if (!client.Equals(WindowExe, StringComparison.OrdinalIgnoreCase) && !renamed && !confirms)
        {
            bus.Info(T($"Отказана връзка от {(client.Length > 0 ? client : T("непозната програма"))}: само прозорецът на Messiah говори с пазача."));
            return;
        }
        using var reader = new StreamReader(pipe, new UTF8Encoding(false));
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        while (!stop.IsCancellationRequested && pipe.IsConnected)
        {
            string? line;
            try { line = await reader.ReadLineAsync(stop); }
            catch { return; }
            if (line == null)
                return;
            try { await writer.WriteLineAsync(Answer(line, confirms)); }
            catch { return; }
        }
    }

    /// <summary>One line in, one line out. confirms: the other side is not the window but the program that confirms changes.</summary>
    internal string Answer(string line, bool confirms)
    {
        JsonNode? id = null;
        var lang = "bg";
        try
        {
            var req = JsonNode.Parse(line)!.AsObject();
            id = req["id"]?.DeepClone();
            var op = req["op"]?.GetValue<string>() ?? "";
            var args = req["args"] as JsonObject ?? new JsonObject();
            object? data = true;
            if (confirms)
            {
                if (op != "confirm")
                    throw new InvalidOperationException(T("Непозната заявка: ") + op);
                confirm.Allow(Str(args, "ticket"), Handle);
                return JsonSerializer.Serialize(new { id, ok = true, data }, Out(lang));
            }
            lang = Speaks(Opt(req, "lang"));
            if (confirm.Needed(op, args))
                // An older window does not know the ticket and only shows the text.
                return JsonSerializer.Serialize(new { id, ok = false, ticket = confirm.Ask(op, args),
                    error = T("Тази промяна отслабва защитата и иска потвърждение от администратор. Затвори Messiah и го отвори отново.") }, Out(lang));
            data = op == "confirmed" ? confirm.Result(Str(args, "ticket")) : Handle(op, args);
            return JsonSerializer.Serialize(new { id, ok = true, data }, Out(lang));
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { id, ok = false, error = ex.Message }, Out(lang));
        }
    }
}

/// <summary>Maker of a network card from the first half of its address (oui.txt next to the program).</summary>
internal static class Oui
{
    private static readonly Lazy<Dictionary<string, string>> Table = new(() =>
    {
        var t = new Dictionary<string, string>();
        var file = Path.Combine(AppContext.BaseDirectory, "oui.txt");
        if (File.Exists(file))
            foreach (var line in File.ReadLines(file))
                if (line.Length > 7 && line[6] == ' ')
                    t[line[..6].ToUpperInvariant()] = line[7..].Trim();
        return t;
    });

    public static string? Maker(string mac)
    {
        var hex = mac.Replace("-", "").Replace(":", "").ToUpperInvariant();
        if (hex.Length < 6)
            return null;
        if ((Convert.ToByte(hex[..2], 16) & 2) != 0)
            return T("сменящ се адрес (телефон или лаптоп)");
        return Table.Value.GetValueOrDefault(hex[..6]);
    }
}
