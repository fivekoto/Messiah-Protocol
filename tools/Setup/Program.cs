// Messiah-Setup-<version>.exe: the graphical installer. This program, with the signed release added to its end by
// Release.ps1 (Messiah.Core.exe make-setup). It checks the release with Messiah's key, takes out the guard, checks
// it too, and lets the guard install (Messiah.Core.exe install-release), which checks everything once more.

using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Messiah.Setup;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new SetupForm());
    }
}

/// <summary>The signed release at the end of this file.</summary>
internal sealed record Package(string Version, string Zip, long ZipAt, long ZipLength, byte[] Manifest, byte[] Sig, string CoreSha256, int Files)
{
    private const string Magic = "MSETUP01";
    private const int FooterSize = 8 + 3 * 8;
    private const string CoreInZip = "Core/Messiah.Core.exe";

    /// <summary>Reads and checks the package: the signature, the manifest, the zip's hash. Throws at the first doubt.</summary>
    public static Package Open(string self)
    {
        using var f = File.OpenRead(self);
        if (f.Length < FooterSize)
            throw new InvalidDataException(Ui.T("Инсталаторът е повреден: няма пакет.", "The installer is damaged: no package inside."));
        f.Seek(-FooterSize, SeekOrigin.End);
        var footer = new byte[FooterSize];
        f.ReadExactly(footer);
        if (Encoding.ASCII.GetString(footer, 0, 8) != Magic)
            throw new InvalidDataException(Ui.T("Инсталаторът е повреден: няма пакет.", "The installer is damaged: no package inside."));
        var zipLen = BitConverter.ToInt64(footer, 8);
        var manLen = BitConverter.ToInt64(footer, 16);
        var sigLen = BitConverter.ToInt64(footer, 24);
        var zipAt = f.Length - FooterSize - sigLen - manLen - zipLen;
        if (zipLen <= 0 || manLen is <= 0 or > 1 << 20 || sigLen is <= 0 or > 4096 || zipAt <= 0)
            throw new InvalidDataException(Ui.T("Инсталаторът е повреден.", "The installer is damaged."));
        f.Seek(zipAt + zipLen, SeekOrigin.Begin);
        var manifest = new byte[manLen];
        f.ReadExactly(manifest);
        var sigText = new byte[sigLen];
        f.ReadExactly(sigText);

        using (var key = ECDsa.Create())
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Messiah.Core.UpdateKey.Public), out _);
            var sig = Convert.FromBase64String(Encoding.ASCII.GetString(sigText).Trim());
            if (!key.VerifyData(manifest, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new InvalidDataException(Ui.T("Подписът на пакета не е на Messiah. Нищо не е инсталирано.", "The package is not signed by Messiah. Nothing was installed."));
        }
        using var doc = JsonDocument.Parse(manifest);
        var root = doc.RootElement;
        var product = root.GetProperty("product").GetString();
        var version = root.GetProperty("version").GetString() ?? "";
        var zip = root.GetProperty("zip").GetString() ?? "";
        var zipSha = root.GetProperty("zipSha256").GetString() ?? "";
        if (product != "Messiah" || !System.Version.TryParse(version, out _) || zip.Length == 0 || zip.IndexOfAny(['/', '\\', ':']) >= 0 ||
            root.GetProperty("zipSize").GetInt64() != zipLen)
            throw new InvalidDataException(Ui.T("Пакетът не е за Messiah или е повреден.", "The package is not Messiah's or is damaged."));
        string? coreSha = null;
        var files = 0;
        foreach (var file in root.GetProperty("files").EnumerateArray())
        {
            files++;
            if (string.Equals(file.GetProperty("path").GetString()?.Replace('/', '\\'), @"Core\Messiah.Core.exe", StringComparison.OrdinalIgnoreCase))
                coreSha = file.GetProperty("sha256").GetString();
        }
        if (coreSha == null)
            throw new InvalidDataException(Ui.T("В пакета липсва пазачът.", "The guard is missing from the package."));

        f.Seek(zipAt, SeekOrigin.Begin);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20];
        var left = zipLen;
        while (left > 0)
        {
            var n = f.Read(buf, 0, (int)Math.Min(buf.Length, left));
            if (n <= 0)
                throw new InvalidDataException(Ui.T("Инсталаторът е повреден.", "The installer is damaged."));
            sha.AppendData(buf, 0, n);
            left -= n;
        }
        if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(zipSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Ui.T("Пакетът не съвпада с подписа: файлът е повреден или променен. Нищо не е инсталирано.",
                                                "The package does not match its signature: the file is damaged or changed. Nothing was installed."));
        return new Package(version, zip, zipAt, zipLen, manifest, sigText, coreSha, files);
    }

    /// <summary>
    /// Writes the release into a new temporary folder as it is published (zip, manifest.json, manifest.sig) and takes
    /// the guard out of it, checked against the signed manifest. Returns the folder and the guard.
    /// </summary>
    public (string Folder, string Core) Prepare(string self)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Messiah-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var zipPath = Path.Combine(folder, Zip);
        using (var f = File.OpenRead(self))
        using (var o = File.Create(zipPath))
        {
            f.Seek(ZipAt, SeekOrigin.Begin);
            var buf = new byte[1 << 20];
            var left = ZipLength;
            while (left > 0)
            {
                var n = f.Read(buf, 0, (int)Math.Min(buf.Length, left));
                o.Write(buf, 0, n);
                left -= n;
            }
        }
        File.WriteAllBytes(Path.Combine(folder, "manifest.json"), Manifest);
        File.WriteAllBytes(Path.Combine(folder, "manifest.sig"), Sig);
        var core = Path.Combine(folder, "guard", "Messiah.Core.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(core)!);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(CoreInZip, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException(Ui.T("В пакета липсва пазачът.", "The guard is missing from the package."));
            entry.ExtractToFile(core);
        }
        using (var s = File.OpenRead(core))
            if (!Convert.ToHexString(SHA256.HashData(s)).Equals(CoreSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Ui.T("Пазачът в пакета не съвпада с подписа.", "The guard in the package does not match its signature."));
        return (folder, core);
    }
}

internal static class Ui
{
    /// <summary>The language chosen in Messiah's window if it was ever installed, else Windows'; the header switches it.</summary>
    public static bool Bg = WindowLanguage() is { } lang ? lang == "bg" : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "bg";

    private static string? WindowLanguage()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Messiah", "window.json");
            return File.Exists(file) ? JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("lang").GetString() : null;
        }
        catch { return null; }
    }
    public static string T(string bg, string en) => Bg ? bg : en;

    public static readonly Color Green = Color.FromArgb(46, 125, 90);
    public static readonly Color Dark = Color.FromArgb(28, 52, 42);
    public static readonly Color Muted = Color.FromArgb(96, 104, 100);
    public static readonly Color Red = Color.FromArgb(190, 50, 40);
    public static readonly Color Band = Color.FromArgb(244, 246, 245);

    /// <summary>The Messiah shield, as the window draws it by the clock.</summary>
    public static Bitmap Shield(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var k = size / 32f;
        using var path = new GraphicsPath();
        path.AddLines(new[] { new PointF(16 * k, 2 * k), new PointF(28 * k, 6 * k), new PointF(28 * k, 15 * k) });
        path.AddBezier(28 * k, 15 * k, 28 * k, 23 * k, 22 * k, 28 * k, 16 * k, 30 * k);
        path.AddBezier(16 * k, 30 * k, 10 * k, 28 * k, 4 * k, 23 * k, 4 * k, 15 * k);
        path.AddLines(new[] { new PointF(4 * k, 15 * k), new PointF(4 * k, 6 * k) });
        path.CloseFigure();
        using var fill = new SolidBrush(Color.FromArgb(111, 191, 160));
        g.FillPath(fill, path);
        using var pen = new Pen(Color.White, 2.6f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[] { new PointF(10 * k, 16 * k), new PointF(14.5f * k, 20.5f * k), new PointF(22 * k, 11 * k) });
        return bmp;
    }

    public static Label Text(string text, float size = 10f, FontStyle style = FontStyle.Regular, Color? color = null) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(600, 0), Font = new Font("Segoe UI", size, style),
        ForeColor = color ?? Color.FromArgb(30, 34, 32), Margin = new Padding(0, 0, 0, 7),
    };

    public static Button Button(string text, bool primary) => new()
    {
        Text = text, AutoSize = true, MinimumSize = new Size(120, 36), Padding = new Padding(12, 0, 12, 0),
        FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10f, primary ? FontStyle.Bold : FontStyle.Regular),
        BackColor = primary ? Green : Color.White, ForeColor = primary ? Color.White : Color.FromArgb(30, 34, 32),
        FlatAppearance = { BorderColor = primary ? Green : Color.FromArgb(200, 205, 202) }, Cursor = Cursors.Hand,
        Margin = new Padding(8, 0, 0, 0),
    };
}

internal sealed class SetupForm : Form
{
    private const string InstallDir = @"C:\Program Files\Messiah";
    private readonly string self = Environment.ProcessPath!;
    private readonly FlowLayoutPanel body = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(36, 26, 36, 10), AutoScroll = true };
    private readonly FlowLayoutPanel buttons = new() { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, 14, 24, 0), WrapContents = false };
    private readonly Label subtitle;
    private readonly LinkLabel language;
    private Package? package;
    private bool busy;

    public SetupForm()
    {
        Text = Ui.T("Инсталиране на Messiah", "Messiah Setup");
        ClientSize = new Size(680, 640);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        Font = new Font("Segoe UI", 10f);
        try { Icon = Icon.ExtractAssociatedIcon(self); } catch { }

        var header = new Panel { Dock = DockStyle.Top, Height = 112, BackColor = Ui.Dark };
        header.Controls.Add(new PictureBox { Image = Ui.Shield(60), Size = new Size(60, 60), Location = new Point(34, 26) });
        header.Controls.Add(new Label { Text = "Messiah", Font = new Font("Segoe UI Semibold", 22f), ForeColor = Color.White, AutoSize = true, Location = new Point(104, 16) });
        subtitle = new Label { Text = Ui.T("Пазач за Windows", "A guard for Windows"), Font = new Font("Segoe UI", 10f), ForeColor = Color.FromArgb(190, 215, 205), AutoSize = true, Location = new Point(108, 72) };
        header.Controls.Add(subtitle);
        language = new LinkLabel
        {
            Text = Ui.Bg ? "English" : "Български", AutoSize = true, Font = new Font("Segoe UI", 9.5f), LinkColor = Color.FromArgb(190, 215, 205),
            ActiveLinkColor = Color.White, LinkBehavior = LinkBehavior.HoverUnderline, Location = new Point(ClientSize.Width - 110, 16),
        };
        language.LinkClicked += async (_, _) =>
        {
            Ui.Bg = !Ui.Bg;
            language.Text = Ui.Bg ? "English" : "Български";
            Text = Ui.T("Инсталиране на Messiah", "Messiah Setup");
            await Welcome();
        };
        header.Controls.Add(language);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 66, BackColor = Ui.Band };
        footer.Controls.Add(buttons);
        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);

        FormClosing += (_, e) => { if (busy) e.Cancel = true; };
        Shown += async (_, _) => await Welcome();
    }

    private void Page(params Control[] controls)
    {
        body.SuspendLayout();
        body.Controls.Clear();
        body.Controls.AddRange(controls);
        body.ResumeLayout();
    }

    private void Buttons(params Button[] list)
    {
        buttons.Controls.Clear();
        buttons.Controls.AddRange(list);
        if (list.Length > 0)
            AcceptButton = list[0];
    }

    private static Version? Installed()
    {
        try
        {
            var core = Path.Combine(InstallDir, @"Core\Messiah.Core.exe");
            return File.Exists(core) && Version.TryParse(FileVersionInfo.GetVersionInfo(core).FileVersion, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
        }
        catch { return null; }
    }

    private async Task Welcome()
    {
        var check = Ui.Text(Ui.T("Проверка на пакета…", "Checking the package…"), 9.5f, FontStyle.Regular, Ui.Muted);
        var install = Ui.Button(Ui.T("Инсталирай", "Install"), true);
        install.Enabled = false;
        var cancel = Ui.Button(Ui.T("Отказ", "Cancel"), false);
        cancel.Click += (_, _) => Close();
        install.Click += async (_, _) => await Install();
        Buttons(install, cancel);

        var installed = Installed();
        var where = Ui.Text(Ui.T($"Програмата: {InstallDir}  ·  данните: C:\\ProgramData\\Messiah", $"Program: {InstallDir}  ·  data: C:\\ProgramData\\Messiah"), 9.5f, FontStyle.Regular, Ui.Muted);
        Page(
            Ui.Text(Ui.T("Инсталиране на Messiah", "Install Messiah"), 15f, FontStyle.Bold),
            Ui.Text(Ui.T("Messiah следи какво правят програмите с файловете, тайните и мрежата ти и те предупреждава, когато нещо не е наред.",
                         "Messiah watches what programs do with your files, secrets and network, and warns you when something is wrong.")),
            Ui.Text(Ui.T("•  Пазачът работи като услуга на Windows и тръгва с компютъра.\n•  Прозорецът му е до часовника и тръгва, когато влезеш.\n•  Обновява се само от издания, подписани с ключа на Messiah, и само след твое потвърждение.",
                         "•  The guard runs as a Windows service and starts with the computer.\n•  Its window sits by the clock and starts when you sign in.\n•  It updates only from releases signed with Messiah's key, and only when you agree."), 10f),
            where, check);

        try
        {
            package ??= await Task.Run(() => Package.Open(self));
            subtitle.Text = Ui.T($"Пазач за Windows · версия {package.Version}", $"A guard for Windows · version {package.Version}");
            check.ForeColor = Ui.Green;
            check.Text = Ui.T($"✓  Пакетът е подписан с ключа на Messiah и всичките {package.Files} файла са цели.",
                              $"✓  The package is signed with Messiah's key and all {package.Files} files are complete.");
            var mine = Version.Parse(package.Version);
            if (installed != null)
            {
                install.Text = installed < mine ? Ui.T("Обнови", "Update") : Ui.T("Инсталирай", "Install");
                var note = installed < mine
                    ? Ui.T($"Инсталирана е {installed.ToString(3)}: ще бъде обновена до {package.Version}. Данните и настройките остават.",
                           $"{installed.ToString(3)} is installed: it will be updated to {package.Version}. Data and settings stay.")
                    : installed == mine
                        ? Ui.T($"{package.Version} вече е инсталирана: ще бъде поставена наново. Данните и настройките остават.",
                               $"{package.Version} is already installed: it will be put in again. Data and settings stay.")
                        : Ui.T($"Инсталирана е по-нова версия ({installed.ToString(3)}). Ако продължиш, ще бъде заменена с {package.Version}.",
                               $"A newer version ({installed.ToString(3)}) is installed. If you go on, it will be replaced with {package.Version}.");
                body.Controls.Add(Ui.Text(note, 9.5f, FontStyle.Regular, installed > mine ? Ui.Red : Ui.Muted));
            }
            install.Enabled = true;
            install.Focus();
        }
        catch (Exception ex)
        {
            check.ForeColor = Ui.Red;
            check.Text = "✗  " + ex.Message;
        }
    }

    private async Task Install()
    {
        busy = true;
        language.Visible = false;
        var bar = new ProgressBar { Width = 560, Height = 10, Maximum = 8, Style = ProgressBarStyle.Continuous, Margin = new Padding(0, 6, 0, 14) };
        var status = Ui.Text(Ui.T("Подготовка…", "Preparing…"));
        var log = new TextBox { Multiline = true, ReadOnly = true, Width = 560, Height = 150, BorderStyle = BorderStyle.FixedSingle, BackColor = Ui.Band, Font = new Font("Segoe UI", 9f), ScrollBars = ScrollBars.Vertical };
        Page(Ui.Text(Ui.T("Инсталиране…", "Installing…"), 15f, FontStyle.Bold), bar, status, log);
        Buttons();
        ControlBox = false;

        string? folder = null;
        var lines = new List<string>();
        int code;
        try
        {
            (folder, var core) = await Task.Run(() => package!.Prepare(self));
            bar.Value = 1;
            var start = new ProcessStartInfo(core)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                ArgumentList = { "install-release", folder, "--quiet", "--no-window" },
            };
            using var p = Process.Start(start)!;
            p.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data))
                    return;
                BeginInvoke(() =>
                {
                    lines.Add(e.Data);
                    status.Text = e.Data;
                    log.AppendText(e.Data + Environment.NewLine);
                    bar.Value = Math.Min(bar.Maximum, bar.Value + 1);
                });
            };
            p.BeginOutputReadLine();
            await p.WaitForExitAsync();
            code = p.ExitCode;
        }
        catch (Exception ex)
        {
            lines.Add(ex.Message);
            code = 1;
        }
        finally
        {
            if (folder != null)
                try { Directory.Delete(folder, recursive: true); } catch { }
            busy = false;
            ControlBox = true;
        }
        if (code == 0)
            Finished();
        else
            Failed(lines.LastOrDefault(l => !l.Contains("Нищо друго") && !l.Contains("Nothing else")) ?? Ui.T("Непозната грешка.", "Unknown error."));
    }

    private void Finished()
    {
        var open = new CheckBox { Text = Ui.T("Отвори Messiah сега", "Open Messiah now"), Checked = true, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        Page(
            Ui.Text(Ui.T("Messiah е инсталиран", "Messiah is installed"), 15f, FontStyle.Bold, Ui.Green),
            Ui.Text(Ui.T("Пазачът работи и ще тръгва с компютъра. Иконата на Messiah е до часовника: оттам се отваря прозорецът.",
                         "The guard is running and will start with the computer. Messiah's icon is by the clock: the window opens from there.")),
            Ui.Text(Ui.T("Първите дни Messiah учи кое е нормално на този компютър и записва новото тихо. Премахва се от Настройки → Приложения → Инсталирани приложения.",
                         "For the first days Messiah learns what is normal on this computer and notes new things quietly. Remove it from Settings → Apps → Installed apps."), 9.5f, FontStyle.Regular, Ui.Muted),
            open);
        var done = Ui.Button(Ui.T("Готово", "Done"), true);
        done.Click += (_, _) =>
        {
            // As the person who is signed in, not as administrator: explorer starts it with normal rights.
            if (open.Checked)
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Path.Combine(InstallDir, "Messiah.exe")}\"") { UseShellExecute = false })?.Dispose(); } catch { }
            Close();
        };
        Buttons(done);
    }

    private void Failed(string why)
    {
        Page(
            Ui.Text(Ui.T("Инсталирането не успя", "Setup did not finish"), 15f, FontStyle.Bold, Ui.Red),
            Ui.Text(why),
            Ui.Text(Ui.T("Ако е имало инсталиран Messiah, той е оставен или върнат както беше.", "If Messiah was installed, it was left or put back as it was."), 9.5f, FontStyle.Regular, Ui.Muted));
        var close = Ui.Button(Ui.T("Затвори", "Close"), false);
        close.Click += (_, _) => Close();
        Buttons(close);
    }
}
