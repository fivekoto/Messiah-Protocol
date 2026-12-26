using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace Messiah.App;

/// <summary>
/// Messiah.exe --uninstall, what Installed apps runs: a window that asks (and whether to delete the data), then
/// the guard removes Messiah as administrator (Messiah.Core.exe uninstall --quiet). This window first moves to a
/// copy in the temporary folder: the guard deletes the Program Files folder, this file included.
/// </summary>
internal static class Uninstall
{
    private static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Messiah");
    /// <summary>The language chosen in Messiah's window; Windows' language if none was chosen.</summary>
    private static readonly bool Bg = WindowLanguage() is { } lang ? lang == "bg" : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "bg";

    private static string? WindowLanguage()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Messiah", "window.json");
            return File.Exists(file) ? System.Text.Json.JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("lang").GetString() : null;
        }
        catch { return null; }
    }
    private static string T(string bg, string en) => Bg ? bg : en;

    public static void Run()
    {
        var self = Environment.ProcessPath!;
        if (Path.GetFullPath(self).StartsWith(InstallDir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            var copy = Path.Combine(Path.GetTempPath(), $"Messiah-uninstall-{Guid.NewGuid():N}.exe");
            try
            {
                File.Copy(self, copy);
                Process.Start(new ProcessStartInfo(copy) { ArgumentList = { "--uninstall" }, UseShellExecute = false })?.Dispose();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Messiah", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }
        Application.Run(new UninstallForm(self));
    }

    private sealed class UninstallForm : Form
    {
        private static readonly Color Green = Color.FromArgb(46, 125, 90);
        private static readonly Color Dark = Color.FromArgb(28, 52, 42);
        private static readonly Color Muted = Color.FromArgb(96, 104, 100);
        private static readonly Color Red = Color.FromArgb(190, 50, 40);
        private readonly string self;
        private readonly FlowLayoutPanel body, buttons;
        private bool busy;

        public UninstallForm(string self)
        {
            this.self = self;
            scale = DeviceDpi / 96f;
            body = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(K(36), K(26), K(36), K(10)), AutoScroll = true };
            buttons = new() { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, K(14), K(24), 0), WrapContents = false };
            Text = T("Премахване на Messiah", "Remove Messiah");
            ClientSize = new Size(K(600), K(380));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            Font = new Font("Segoe UI", 10f);
            try { Icon = Icon.ExtractAssociatedIcon(self); } catch { }

            var header = new Panel { Dock = DockStyle.Top, Height = K(88), BackColor = Dark };
            header.Controls.Add(new PictureBox { Image = Shield(K(48)), Size = new Size(K(48), K(48)), Location = new Point(K(34), K(20)) });
            header.Controls.Add(new Label { Text = "Messiah", Font = new Font("Segoe UI Semibold", 20f), ForeColor = Color.White, AutoSize = true, Location = new Point(K(94), K(20)) });
            var footer = new Panel { Dock = DockStyle.Bottom, Height = K(66), BackColor = Color.FromArgb(244, 246, 245) };
            footer.Controls.Add(buttons);
            Controls.Add(body);
            Controls.Add(footer);
            Controls.Add(header);
            FormClosing += (_, e) => { if (busy) e.Cancel = true; };
            Ask();
        }

        /// <summary>Sizes are written for a screen at 100 % and grow with Windows' scaling, as the text does by itself.</summary>
        private static int K(int size) => (int)Math.Round(size * scale);
        private static float scale = 1;

        /// <summary>As tall as what is on the page, so nothing is hidden; on a very small screen the page scrolls.</summary>
        private void Fit()
        {
            var text = body.Padding.Vertical + body.Controls.Cast<Control>().Sum(c => c.GetPreferredSize(c.MaximumSize).Height + c.Margin.Vertical);
            var others = Controls.Cast<Control>().Where(c => c != body).Sum(c => c.Height);
            var room = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(ClientSize.Width, Math.Min(Math.Max(K(380), text + others), room.Height - (Height - ClientSize.Height)));
            if (Bottom > room.Bottom)
                Top = Math.Max(room.Top, room.Bottom - Height);
        }

        private static Label Line(string text, float size = 10f, FontStyle style = FontStyle.Regular, Color? color = null) => new()
        {
            Text = text, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(K(520), 0), Font = new Font("Segoe UI", size, style),
            ForeColor = color ?? Color.FromArgb(30, 34, 32), Margin = new Padding(0, 0, 0, K(8)),
        };

        private static Button Button(string text, bool primary, Color? color = null) => new()
        {
            Text = text, AutoSize = true, MinimumSize = new Size(K(120), K(36)), Padding = new Padding(K(12), 0, K(12), 0),
            FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10f, primary ? FontStyle.Bold : FontStyle.Regular),
            BackColor = primary ? color ?? Green : Color.White, ForeColor = primary ? Color.White : Color.FromArgb(30, 34, 32),
            FlatAppearance = { BorderColor = primary ? color ?? Green : Color.FromArgb(200, 205, 202) }, Cursor = Cursors.Hand,
            Margin = new Padding(K(8), 0, 0, 0),
        };

        private void Page(params Control[] controls)
        {
            body.Controls.Clear();
            body.Controls.AddRange(controls);
            Fit();
        }

        private void Buttons(params Button[] list)
        {
            buttons.Controls.Clear();
            buttons.Controls.AddRange(list);
        }

        private void Ask()
        {
            var data = new CheckBox
            {
                Text = T("Изтрий и данните му (сигнали, история, настройки)", "Also delete its data (signals, history, settings)"),
                AutoSize = true, Margin = new Padding(0, K(6), 0, K(4)),
            };
            Page(
                Line(T("Да премахна ли Messiah?", "Remove Messiah?"), 15f, FontStyle.Bold),
                Line(T("Пазачът спира и се маха от Windows, заедно с прозореца и записа за старт. Програмите, на които Messiah е спрял интернета, ще го получат обратно.",
                       "The guard stops and is removed from Windows, with the window and its start-up entry. Programs whose internet Messiah cut get it back.")),
                data,
                Line(T("Ако запазиш данните (C:\\ProgramData\\Messiah), при нова инсталация Messiah продължава оттам, докъдето е стигнал.",
                       "If you keep the data (C:\\ProgramData\\Messiah), a new install continues where this one stopped."), 9.5f, FontStyle.Regular, Muted));
            var remove = Button(T("Премахни", "Remove"), true, Red);
            var cancel = Button(T("Отказ", "Cancel"), false);
            remove.Click += async (_, _) => await Remove(data.Checked);
            cancel.Click += (_, _) => Close();
            Buttons(cancel, remove);
            AcceptButton = cancel;
            CancelButton = cancel;
        }

        private async Task Remove(bool deleteData)
        {
            busy = true;
            ControlBox = false;
            var bar = new ProgressBar { Width = K(520), Height = K(10), Style = ProgressBarStyle.Marquee, Margin = new Padding(0, K(6), 0, K(14)) };
            Page(Line(T("Премахване…", "Removing…"), 15f, FontStyle.Bold), bar, Line(T("Windows ще поиска права на администратор.", "Windows will ask for administrator rights."), 9.5f, FontStyle.Regular, Muted));
            Buttons();
            int code;
            try
            {
                var start = new ProcessStartInfo(Path.Combine(InstallDir, @"Core\Messiah.Core.exe"))
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                    ArgumentList = { "uninstall", "--quiet", "--also-delete", self },
                };
                if (deleteData)
                    start.ArgumentList.Add("--delete-data");
                using var p = Process.Start(start)!;
                await p.WaitForExitAsync();
                code = p.ExitCode;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                code = -1; // "No" to the administrator question
            }
            catch
            {
                code = 1;
            }
            busy = false;
            ControlBox = true;
            if (code == -1)
                Ask();
            else
                Finished(code, deleteData);
        }

        private void Finished(int code, bool deleteData)
        {
            var close = Button(T("Затвори", "Close"), true);
            close.Click += (_, _) => Close();
            if (code == 0)
                Page(Line(T("Messiah е премахнат", "Messiah is removed"), 15f, FontStyle.Bold, Green),
                     Line(deleteData ? T("Данните му също са изтрити.", "Its data is deleted too.") : T("Данните му остават в C:\\ProgramData\\Messiah.", "Its data stays in C:\\ProgramData\\Messiah.")));
            else
                Page(Line(T("Премахването не завърши", "Removing did not finish"), 15f, FontStyle.Bold, Red),
                     Line(T("Опитай отново от Инсталирани приложения. Ако не стане, отвори PowerShell като администратор и пусни:",
                            "Try again from Installed apps. If it does not work, open PowerShell as administrator and run:")),
                     Line("& \"C:\\Program Files\\Messiah\\Core\\Messiah.Core.exe\" uninstall", 9.5f));
            Buttons(close);
            AcceptButton = close;
        }

        private static Bitmap Shield(int size)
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
    }
}
