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
        ["root-cert"] = "system",
        ["extension"] = "system",
        ["first-net"] = "net",
        ["remote-tool"] = "net",
        ["rdp"] = "net",
        ["gateway"] = "net",
        ["lan-device"] = "net",
        ["wifi"] = "net",
        ["camera"] = "devices",
        ["usb"] = "devices",
        ["messiah-stopped"] = "messiah",
        ["rule-off"] = "messiah",
    };

    public static readonly Rule[] All =
    {
        new("guard", "Защитени папки", "Програма влезе в папка, която си защитил (и може да бъде спряна)."),
        new("bait", "Стръв в защитените папки", "Програма отвори файла-стръв, който никой не отваря нарочно."),
        new("sweep", "Претърсване на лични файлове", "Програма чете много твои файлове за кратко време."),
        new("mass-change", "Масова промяна", "Програма променя или трие много твои файлове (като криптиращ вирус)."),
        new("secret", "Достъп до тайни", "Чужда програма отваря пароли, бисквитки, ключове, .env, портфейли."),
        new("leak", "Изнасяне на данни", "Програма прочете твои файлове и изпрати данни навън."),
        new("command", "Опасни команди", "Сваляне и пускане на код, отслабване на Defender, триене на резервни копия."),
        new("hidden", "Скрити команди", "PowerShell с кодиран текст (Messiah го разчита и показва)."),
        new("from-document", "Команда от поща или документ", "Поща, Office, PDF или браузър пуска команда или скрипт."),
        new("scan", "Сканиране отвън", "Някой от интернет търси пароли и ключове в програма на компютъра, която приема връзки (уеб сървър)."),
        new("agent-file", "Файлове с инструкции за агенти", "Опасна команда, скрит текст или нова автоматична команда в CLAUDE.md, AGENTS.md, настройките и MCP на агентите."),
        new("ai-script", "Команди на ИИ агенти", "ИИ инструмент пуска скрипт или команда (сиво, за историята)."),
        new("script", "Скрипт от непозната програма", "Програма извън Program Files пуска скрипт."),
        new("new-program", "Програма от Изтеглени/Temp", "Пусната е програма от Изтеглени или временна папка."),
        new("autorun", "Старт с Windows", "Нещо се добави към програмите, услугите и задачите, които тръгват сами."),
        new("defender", "Windows Defender", "Defender е изключен или има ново изключение."),
        new("firewall", "Защитна стена", "Стената е изключена или пуска нова програма отвън."),
        new("proxy", "Прокси", "Трафикът е пренасочен през прокси."),
        new("dns", "DNS", "Сменен е DNS сървърът."),
        new("hosts", "Файл hosts", "Добавен е ред, който пренасочва сайт."),
        new("bad-address", "Опасни адреси", "Програма праща към адрес от списък с известни лоши адреси (списъкът се сваля два пъти на ден, нищо не се изпраща)."),
        new("known-bad-file", "Познати вредни програми", "Неподписана програма, позната като вредна по отпечатъка си (само с твой ключ; пращат се отпечатъци, не файлове)."),
        new("root-cert", "Нов коренен сертификат", "В доверените корени е добавен сертификат, с който може да се подслушва HTTPS."),
        new("extension", "Разширения на браузъра", "В браузър е добавено ново разширение."),
        new("listen", "Отворени портове", "Програма започна да приема връзки от мрежата."),
        new("camera", "Камера и микрофон", "Програма включи камерата или микрофона."),
        new("replaced", "Подменени програми", "Позната програма е сменена и е загубила подписа си или е от друг издател."),
        new("first-net", "Първа връзка към интернет", "Програма излиза в интернет за първи път на този компютър."),
        new("remote-tool", "Програми за отдалечен достъп", "Пусната е AnyDesk, TeamViewer, Quick Assist и подобни."),
        new("rdp", "Отдалечен работен плот", "Някой влезе в компютъра през Remote Desktop."),
        new("gateway", "Подмяна на рутера", "Друго устройство се представя за рутера (ARP подмяна)."),
        new("lan-device", "Нови устройства в мрежата", "В домашната мрежа се появи непознато устройство."),
        new("wifi", "Фалшива Wi-Fi", "Позната мрежа идва от друга точка или е по-слабо защитена."),
        new("usb", "Нови USB устройства", "Включена е нова флашка, клавиатура или мрежова карта."),
        new("messiah-stopped", "Messiah беше спрян", "Пазачът е бил спрян, докато Windows работи.", CanTurnOff: false),
        new("rule-off", "Изключено правило", "Някое правило е изключено в настройките.", CanTurnOff: false),
    };

    public static Rule? Find(string kind) => All.FirstOrDefault(r => r.Kind == kind);
}
