namespace Messiah.Core;

/// <summary>Every rule Messiah has, with the name and the one-line meaning shown in settings.</summary>
internal static class Catalog
{
    public sealed record Rule(string Kind, string Name, string Meaning, bool CanTurnOff = true)
    {
        /// <summary>The section in settings: files, commands, system, net, devices, messiah.</summary>
        public string Group => Groups[Kind];
    }

    private static readonly Dictionary<string, string> Groups = new()
    {
        ["guard"] = "files",
        ["bait"] = "files",
        ["sweep"] = "files",
        ["mass-change"] = "files",
        ["secret"] = "files",
        ["leak"] = "files",
        ["site-leak"] = "files",
        ["mail-leak"] = "files",
        ["command"] = "commands",
        ["hidden"] = "commands",
        ["from-document"] = "commands",
        ["agent-file"] = "commands",
        ["ai-script"] = "commands",
        ["script"] = "commands",
        ["new-program"] = "commands",
        ["autorun"] = "system",
        ["defender"] = "system",
        ["firewall"] = "system",
        ["proxy"] = "system",
        ["dns"] = "system",
        ["hosts"] = "system",
        ["replaced"] = "system",
        ["scan"] = "net",
        ["listen"] = "net",
        ["bad-address"] = "net",
        ["known-bad-file"] = "system",
        ["windows-upgrade"] = "system",
        ["root-cert"] = "system",
        ["extension"] = "system",
        ["first-net"] = "net",
        ["remote-tool"] = "net",
        ["rdp"] = "net",
        ["gateway"] = "net",
        ["router-door"] = "net",
        ["lan-device"] = "net",
        ["wifi"] = "net",
        ["camera"] = "devices",
        ["peek"] = "devices",
        ["usb"] = "devices",
        ["usb-copy"] = "devices",
        ["messiah-stopped"] = "messiah",
        ["memory"] = "system",
        ["hidden-load"] = "system",
        ["rule-off"] = "messiah",
    };

    public static readonly Rule[] All =
    {
        new("guard", T("Защитени папки"), T("Програма влезе в папка, която си защитил (и може да бъде спряна).")),
        new("bait", T("Стръв в защитените папки"), T("Програма отвори файла-стръв, който никой не отваря нарочно.")),
        new("sweep", T("Претърсване на лични файлове"), T("Програма чете много твои файлове за кратко време.")),
        new("mass-change", T("Масова промяна"), T("Програма променя или трие много твои файлове или трие много файлове от твой проект, на който и да е диск.")),
        new("secret", T("Достъп до тайни"), T("Чужда програма отваря пароли, бисквитки, ключове, .env, портфейли.")),
        new("leak", T("Изнасяне на данни"), T("Програма прочете твои файлове и изпрати данни навън.")),
        new("mail-leak", T("Изтекъл имейл"), T("Имейл, който си казал на Messiah да помни, се появи в нов теч.")),
        new("site-leak", T("Изтекли данни от твой сайт"), T("Сайт, в който си отбелязал, че имаш профил, е в списъка с известните течове.")),
        new("command", T("Опасни команди"), T("Сваляне и пускане на код, отслабване на Defender, триене на резервни копия, заключване на диск с BitLocker.")),
        new("hidden", T("Скрити команди"), T("PowerShell с кодиран текст (Messiah го разчита и показва).")),
        new("from-document", T("Команда от поща или документ"), T("Поща, Office, PDF или браузър пуска команда или скрипт.")),
        new("scan", T("Сканиране отвън"), T("Някой от интернет търси пароли и ключове в програма на компютъра, която приема връзки (уеб сървър).")),
        new("agent-file", T("Файлове с инструкции за агенти"), T("Опасна команда, скрит текст или нова автоматична команда в CLAUDE.md, AGENTS.md, настройките и MCP на агентите.")),
        new("ai-script", T("Команди на ИИ агенти"), T("ИИ инструмент пуска скрипт или команда (сиво, за историята).")),
        new("script", T("Скрипт от непозната програма"), T("Програма извън Program Files пуска скрипт.")),
        new("new-program", T("Програма от Изтеглени/Temp"), T("Пусната е програма от Изтеглени или временна папка.")),
        new("autorun", T("Старт с Windows"), T("Нещо се добави към програмите, услугите и задачите, които тръгват сами.")),
        new("windows-upgrade", T("Обновяване на Windows"), T("Един общ сигнал за промените след голямо обновяване на Windows, вместо по един за всяка.")),
        new("defender", "Windows Defender", T("Defender е изключен или има ново изключение.")),
        new("firewall", T("Защитна стена"), T("Стената е изключена или пуска нова програма отвън.")),
        new("proxy", T("Прокси"), T("Трафикът е пренасочен през прокси.")),
        new("dns", "DNS", T("Сменен е DNS сървърът.")),
        new("hosts", T("Файл hosts"), T("Добавен е ред, който пренасочва сайт.")),
        new("bad-address", T("Опасни адреси"), T("Програма праща към адрес от списък с известни лоши адреси (списъкът се сваля два пъти на ден, нищо не се изпраща).")),
        new("known-bad-file", T("Познати вредни програми"), T("Неподписана програма, позната като вредна по отпечатъка си (само с твой ключ; пращат се отпечатъци, не файлове).")),
        new("root-cert", T("Нов коренен сертификат"), T("В доверените корени е добавен сертификат, с който може да се подслушва HTTPS.")),
        new("extension", T("Разширения на браузъра"), T("Ново разширение в браузър, повече права за някое или обновяване на такова, което вижда всички сайтове (сиво).")),
        new("listen", T("Отворени портове"), T("Програма започна да приема връзки от мрежата. Ако стената ги спира, сигналът е сив.")),
        new("camera", T("Камера и микрофон"), T("Програма включи камерата или микрофона.")),
        new("peek", T("Клавиши, копирано и екран"), T("Непозната програма следи клавиатурата, чете всичко, което копираш, или снима екрана.")),
        new("replaced", T("Подменени програми"), T("Позната програма е сменена и е загубила подписа си или е от друг издател.")),
        new("first-net", T("Първа връзка към интернет"), T("Програма излиза в интернет за първи път на този компютър.")),
        new("remote-tool", T("Програми за отдалечен достъп"), T("Пусната е AnyDesk, TeamViewer, Quick Assist и подобни.")),
        new("rdp", T("Отдалечен работен плот"), T("Някой влезе в компютъра през Remote Desktop.")),
        new("router-door", T("Врати в рутера"), T("Програма или устройство отвори врата в рутера, през която се влиза от интернет (UPnP).")),
        new("gateway", T("Подмяна на рутера"), T("Друго устройство се представя за рутера (ARP подмяна).")),
        new("lan-device", T("Нови устройства в мрежата"), T("В домашната мрежа се появи непознато устройство.")),
        new("wifi", T("Фалшива Wi-Fi"), T("Позната мрежа идва от друга точка или е по-слабо защитена.")),
        new("usb", T("Нови USB устройства"), T("Включена е нова флашка, клавиатура или мрежова карта.")),
        new("usb-copy", T("Копиране на USB диск"), T("Много твои файлове или тайна бяха копирани на флашка или външен диск.")),
        new("memory", T("Паметта свършва"), T("Windows почти няма памет за програмите. Казва кои я държат.")),
        new("hidden-load", T("Скрито натоварване"), T("Непозната програма товари процесора дълго, само докато те няма (така работи скритото копаене на криптовалута).")),
        new("messiah-stopped", T("Messiah беше спрян"), T("Пазачът или наблюдението му е било спряно, докато Windows работи."), CanTurnOff: false),
        new("rule-off", T("Изключено правило"), T("Някое правило е изключено в настройките."), CanTurnOff: false),
    };

    public static Rule? Find(string kind) => All.FirstOrDefault(r => r.Kind == kind);
}
