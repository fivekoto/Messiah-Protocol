using System.Collections.Concurrent;

namespace Messiah.Core;

/// <summary>
/// Looks at program files away from the ETW thread: who signed them, whether a known program was replaced,
/// and whether a program reaches the internet for the first time.
/// </summary>
internal sealed class Inspector : IDisposable
{
    private enum Job { Started, Baseline, FirstNet }

    private readonly SignalBus bus;
    private readonly BlockingCollection<(Job Job, string Image, Proc? Proc, string? Where)> queue = new(5000);
    private readonly ConcurrentDictionary<string, (DateTime Written, string? Signer)> signers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> netAsked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Thread thread;

    public Inspector(SignalBus bus)
    {
        this.bus = bus;
        thread = Steady.Start("Inspector", Work, default, bus.Info, ThreadPriority.BelowNormal)!;
    }

    public void Started(Proc p, bool baseline)
    {
        if (p.Image.Contains('\\') && !Rules.IsWindows(p.Image))
            queue.TryAdd((baseline ? Job.Baseline : Job.Started, p.Image, p, null));
    }

    /// <summary>Called for every send to the internet; only the first per program reaches the queue.</summary>
    public void Sent(Proc p, string where)
    {
        if (!p.Image.Contains('\\') || Rules.IsWindows(p.Image) || p.Pid == 4)
            return;
        lock (netAsked)
            if (!netAsked.Add(Rules.Stable(p.Image)))
                return;
        queue.TryAdd((Job.FirstNet, p.Image, p, where));
    }

    private void Work()
    {
        foreach (var (job, image, proc, where) in queue.GetConsumingEnumerable())
        {
            Steady.Rest(default);
            try
            {
                if (job == Job.FirstNet)
                    FirstNet(image, proc!, where!);
                else
                    CheckReplaced(image, proc, job == Job.Baseline);
            }
            catch (Exception ex) { Steady.Try("Inspector", () => bus.Info(T($"Проверка на {Path.GetFileName(image)}: {ex.Message}")), null); }
        }
    }

    private string? SignerOf(string image, DateTime written)
    {
        if (signers.TryGetValue(image, out var known) && known.Written == written)
            return known.Signer;
        var signer = Native.Signer(image);
        signers[image] = (written, signer);
        return signer;
    }

    private void CheckReplaced(string image, Proc? p, bool baseline)
    {
        var file = new FileInfo(image);
        if (!file.Exists)
            return;
        var written = file.LastWriteTimeUtc;
        var stamp = written.ToString("O");
        var before = bus.Store.GetProgram(image);
        if (before is { } b && b.Size == file.Length && b.Written == stamp)
            return;
        var signer = SignerOf(image, written);
        bus.Store.SetProgram(image, file.Length, stamp, signer);
        if (before == null || baseline)
        {
            // New here and nobody signed it: is it known as harmful? Not every bad program goes online.
            if (before == null && !baseline && signer == null)
                FileCheck.Later(image, p, start: true);
            return;
        }
        if (signer == null)
            FileCheck.Later(image, p);

        var was = before.Value.Signer;
        if (was != null && signer == was)
            return; // an ordinary update from the same publisher

        var lostSignature = was != null && signer == null;
        var otherSigner = was != null && signer != null;
        bus.Raise(new Signal
        {
            Kind = "replaced",
            Severity = was != null ? Severity.Red : Severity.Yellow,
            Learnable = was == null,
            Title = lostSignature ? T($"{file.Name} е подменена: вече няма подпис")
                  : otherSigner ? T($"{file.Name} е подменена: друг издател")
                  : T($"{file.Name} е сменена"),
            What = T($"{People.Short(image)} е друг файл от последния път (беше {Rules.Kb(before.Value.Size)}, сега {Rules.Kb(file.Length)}).") +
                   (lostSignature ? T($" Преди беше подписана от {was}, сега не е подписана.")
                    : otherSigner ? T($" Преди беше подписана от {was}, сега от {signer}.")
                    : signer != null ? T($" Сега е подписана от {signer}.") : T(" Не е подписана, затова не може да се каже кой я е сменил.")),
            Why = was != null
                ? T("Обновленията идват от същия издател. Програма, която е загубила подписа си или е подписана от друг, може да е заменена със зловредна.")
                : T("Зловредните програми се скриват, като заменят позната програма."),
            Todo = was != null
                ? T("Не я пускай повече. Изтрий я и я инсталирай отново от сайта на производителя.")
                : T("Ако току-що си обновил програмата, натисни „Това е нормално“. Ако не — провери я."),
            Key = $"replaced|{image.ToLowerInvariant()}|{signer}",
            Pid = p?.Pid ?? 0, Process = file.Name, Image = image, Facts = p?.Facts(),
        });
    }

    private void FirstNet(string image, Proc p, string where)
    {
        var key = "net|" + Rules.Stable(image);
        if (!bus.Store.FirstTime(key))
            return;
        var file = new FileInfo(image);
        var signer = file.Exists ? SignerOf(image, file.LastWriteTimeUtc) : null;
        if (signer == null && file.Exists)
            FileCheck.Later(image, p);
        bus.Raise(new Signal
        {
            Kind = "first-net",
            Severity = signer != null ? Severity.Gray : Severity.Yellow,
            Learnable = true,
            Title = T($"{file.Name} излезе в интернет за първи път"),
            What = T($"{People.Short(image)} се свърза с {Names.Label(where)}") +
                   (signer != null ? T($". Подписана е от {signer}.") : T(". Програмата не е подписана: не се знае кой я е направил.")) +
                   (p.Ai != null ? T($" Пусната е от ИИ инструмента {p.Ai.Name}.") : ""),
            Why = T("Всяка програма, която говори с интернет, може да изпраща данни. Новите са тези, които още не познаваш."),
            Todo = signer != null
                ? T("Нищо, ако я познаваш.")
                : T("Ако не знаеш каква е тази програма, спри я и блокирай интернета ѝ."),
            Key = key,
            Pid = p.Pid, Process = file.Name, Image = image, Facts = p.Facts(),
        });
    }

    public void Dispose()
    {
        queue.CompleteAdding();
        thread.Join(TimeSpan.FromSeconds(2));
    }
}
