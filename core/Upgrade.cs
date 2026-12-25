using System.Text.Json;

namespace Messiah.Core;

/// <summary>
/// Windows was just upgraded to a new build. The upgrade takes start-up entries and firewall rules away and puts them
/// back within minutes, which used to be some two hundred signals. For an hour after it: an entry that comes back exactly
/// as it was is not news, and new yellow ones are kept in the list as gray and told in one signal together.
/// Red signals stay as they are. The build comes from the kernel, not from the registry, where it could be written.
/// </summary>
internal sealed class Upgrade
{
    private static readonly TimeSpan Lasts = TimeSpan.FromHours(1), Quiet = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> Kinds = new() { "autorun", "firewall", "listen", "replaced" };
    private const string BuildKey = "windowsBuild", StateKey = "upgrade";

    private sealed class State
    {
        public int From { get; set; }
        public int To { get; set; }
        public DateTime Until { get; set; }
        public int Back { get; set; }
        public int Folded { get; set; }
        public List<string> Names { get; set; } = new();
        public DateTime LastAt { get; set; }
    }

    private readonly Store store;
    private readonly object gate = new();
    private State? state;

    public Upgrade(Store store)
    {
        this.store = store;
        try { state = JsonSerializer.Deserialize<State?>(store.GetState(StateKey) ?? "null"); } catch { }
    }

    public bool Active(DateTime now) { lock (gate) return state != null && now < state.Until; }

    /// <summary>At the start of the guard: is this another build than last time?</summary>
    public void Begin(int build, DateTime now)
    {
        lock (gate)
        {
            var known = int.TryParse(store.GetState(BuildKey), out var b) ? b : 0;
            store.SetState(BuildKey, build.ToString());
            if (known == 0 || known == build)
                return;
            state = new State { From = known, To = build, Until = now + Lasts, LastAt = now };
            Save();
        }
    }

    /// <summary>An entry that was there before the upgrade is there again, the same.</summary>
    public void CameBack(DateTime now)
    {
        lock (gate)
            if (state != null)
            {
                state.Back++;
                state.LastAt = now;
                Save();
            }
    }

    /// <summary>The signal as it should be stored: gray when it goes into the common one.</summary>
    public Signal Fold(Signal s)
    {
        if (s.Severity != Severity.Yellow || !Kinds.Contains(s.Kind))
            return s;
        lock (gate)
        {
            if (state == null || s.Time >= state.Until)
                return s;
            state.Folded++;
            state.LastAt = s.Time;
            if (state.Names.Count < 12 && !state.Names.Contains(s.What))
                state.Names.Add(s.What);
            Save();
        }
        return s.As(Severity.Gray);
    }

    /// <summary>The common signal, once nothing new has come for a while; null when there is none to give.</summary>
    public Signal? Summary(DateTime now)
    {
        lock (gate)
        {
            if (state == null || (now - state.LastAt < Quiet && now < state.Until))
                return null;
            var s = state;
            var over = now >= s.Until;
            state = over ? null : new State { From = s.From, To = s.To, Until = s.Until, LastAt = s.Until };
            Save();
            if (s.Back + s.Folded == 0)
                return null;
            var more = s.Folded - s.Names.Count;
            return new Signal
            {
                Kind = "windows-upgrade", Severity = s.Folded > 0 ? Severity.Yellow : Severity.Gray,
                Title = T("Windows беше обновен"),
                What = T($"Windows мина от версия {s.From} на {s.To}. Върнати, както си бяха: {s.Back}. Нови или променени: {s.Folded}.") +
                       (s.Names.Count > 0 ? "\n" + string.Join("\n", s.Names.Select(n => "• " + Rules.Cut(n, 200))) : "") +
                       (more > 0 ? T($"\n…и още {more}.") : ""),
                Why = T("При голямо обновяване Windows сменя много свои записи наведнъж. Вместо по един сигнал за всеки, те са събрани тук; червените сигнали идват отделно, както винаги."),
                Todo = T("Прегледай списъка за програма, която не познаваш. Всеки запис поотделно е в „Сигнали“, сред сивите."),
                Key = $"windows-upgrade|{s.From}|{s.To}|{now:O}",
            };
        }
    }

    private void Save() => store.SetState(StateKey, state == null ? "null" : JsonSerializer.Serialize(state));
}
