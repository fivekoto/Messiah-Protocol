using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace Messiah.Core;

/// <summary>
/// Changes that weaken the protection need administrator rights, although the window has none: any program of yours
/// could press the window's buttons. So such a request only waits here under a number. The window then starts
/// "Messiah.Core.exe confirm number" as administrator, Windows asks you, and only that program, with those rights,
/// can let the change through.
/// </summary>
internal sealed class Confirm
{
    private sealed class Pending
    {
        public required string Op;
        public required JsonObject Args;
        public required DateTime At;
        public bool Done;
        public object? Result;
        public string? Error;
    }

    private static readonly TimeSpan Waits = TimeSpan.FromMinutes(3);
    private readonly Dictionary<string, Pending> pending = new();
    private readonly Store store;
    private readonly Func<Config> config;

    public Confirm(Store store, Func<Config> config)
    {
        this.store = store;
        this.config = config;
    }

    public bool Needed(string op, JsonObject a)
    {
        bool On(string name) => a[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        long Number(string name) => a[name] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
        return op switch
        {
            "setRule" => !On("on"),
            "setNotify" or "setNotifyRule" => Notify.Weaker(config(), op, a["value"]?.ToString() ?? "", a["kind"]?.ToString() ?? ""),
            "removeGuard" or "allowGuard" or "unblock" or "lockGuard" => true,
            "pauseGuard" => Number("minutes") >= 0,
            "setGuardKill" => !On("kill"),
            "startup.off" => ForEveryone(a["key"]?.ToString()),
            "noStart" => ForEveryone(store.SignalById(Number("id"))?["key"] as string),
            _ => false,
        };
    }

    /// <summary>A start-up entry of the whole computer (a service, a task, everyone's): it may be another protection. Your own entries are yours.</summary>
    private static bool ForEveryone(string? key)
    {
        if (key == null)
            return true;
        if (key.StartsWith("autorun|", StringComparison.OrdinalIgnoreCase))
            key = key[8..];
        return !(key.StartsWith("run|S-1-5-21-", StringComparison.OrdinalIgnoreCase) ||
                 (key.StartsWith("startup|", StringComparison.OrdinalIgnoreCase) &&
                  People.Profiles.Any(p => key[8..].StartsWith(p.Home + "\\", StringComparison.OrdinalIgnoreCase))));
    }

    public string Ask(string op, JsonObject args)
    {
        lock (pending)
        {
            foreach (var old in pending.Where(kv => DateTime.UtcNow - kv.Value.At > Waits).Select(kv => kv.Key).ToList())
                pending.Remove(old);
            if (pending.Count >= 50)
                throw new InvalidOperationException(T("Твърде много чакащи промени. Опитай след малко."));
            var ticket = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            pending[ticket] = new Pending { Op = op, Args = (JsonObject)args.DeepClone(), At = DateTime.UtcNow };
            return ticket;
        }
    }

    /// <summary>From the program with administrator rights: does the change, once.</summary>
    public void Allow(string ticket, Func<string, JsonObject, object?> handle)
    {
        Pending p;
        lock (pending)
        {
            if (!pending.TryGetValue(ticket, out p!) || p.Done || DateTime.UtcNow - p.At > Waits)
                throw new InvalidOperationException(T("Няма такава чакаща промяна."));
            p.Done = true;
        }
        try { p.Result = handle(p.Op, p.Args); }
        catch (Exception ex) { p.Error = ex.Message; }
    }

    /// <summary>For the window: what came of it.</summary>
    public object? Result(string ticket)
    {
        lock (pending)
        {
            if (!pending.Remove(ticket, out var p) || !p.Done)
                throw new InvalidOperationException(T("Не е променено: промяната не беше потвърдена."));
            return p.Error == null ? p.Result : throw new InvalidOperationException(p.Error);
        }
    }

    /// <summary>Messiah.Core.exe confirm &lt;number&gt;, started by the window as administrator.</summary>
    public static int Run(string ticket)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Api.PipeName, PipeDirection.InOut);
            pipe.Connect(5000);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false));
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(new JsonObject { ["op"] = "confirm", ["args"] = new JsonObject { ["ticket"] = ticket } }.ToJsonString());
            return JsonNode.Parse(reader.ReadLine() ?? "{}")?["ok"]?.GetValue<bool>() == true ? 0 : 1;
        }
        catch { return 1; }
    }
}
