using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Messiah.App;

/// <summary>
/// Messiah's own small notification above the clock: silent, never takes the keyboard, made when needed and
/// gone after it. The program's icon and what it did; the colour at the side says how urgent it is.
/// </summary>
internal sealed class Notice : Form
{
    internal sealed record Content(string Level, string Title, string Line, string By, string More, Bitmap? Picture);

    private readonly Content content;
    private readonly Action open;
    private readonly System.Windows.Forms.Timer left = new() { Interval = 250 };
    private readonly bool dark;
    private int remaining;
    private bool overClose;

    public Notice(Content content, Action open, bool? dark = null)
    {
        (this.content, this.open, this.dark) = (content, open, dark ?? DarkApps());
        remaining = content.Level == "now" ? 15_000 : 8_000;
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Text = AccessibleName = content.Title;
        AccessibleDescription = content.Line;
        AccessibleRole = AccessibleRole.Alert;
        Location = Screen.PrimaryScreen!.WorkingArea.Location; // so that it is measured for that screen
        left.Tick += (_, _) =>
        {
            // Under the mouse, or with the screen locked, it waits for you.
            if (Bounds.Contains(MousePosition) || State() == NotPresent)
                return;
            if ((remaining -= left.Interval) <= 0)
                Close();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008; // no activation, not in Alt+Tab, on top
            return p;
        }
    }

    private int Px(double at96) => (int)Math.Round(at96 * DeviceDpi / 96.0);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        BackColor = dark ? Color.FromArgb(31, 34, 30) : Color.White;
        var round = 2;
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int)); // round corners; Windows 10 keeps them square
        using var g = CreateGraphics();
        var height = Draw(g, measure: true);
        var area = Screen.PrimaryScreen!.WorkingArea;
        Bounds = new Rectangle(area.Right - Px(372) - Px(14), area.Bottom - height - Px(14), Px(372), height);
        left.Start();
    }

    protected override void OnPaint(PaintEventArgs e) => Draw(e.Graphics, measure: false);

    /// <summary>Draws it, or only says how tall it will be.</summary>
    private int Draw(Graphics g, bool measure)
    {
        Color ink = dark ? Color.FromArgb(233, 232, 226) : Color.FromArgb(29, 31, 28), muted = dark ? Color.FromArgb(154, 157, 150) : Color.FromArgb(107, 110, 104);
        var tone = content.Level switch
        {
            "now" => dark ? Color.FromArgb(236, 106, 94) : Color.FromArgb(196, 55, 44),
            "later" => dark ? Color.FromArgb(226, 176, 74) : Color.FromArgb(184, 126, 0),
            _ => dark ? Color.FromArgb(111, 191, 160) : Color.FromArgb(46, 107, 87),
        };
        using var bold = new Font("Segoe UI Semibold", Px(14.5), GraphicsUnit.Pixel);
        using var plain = new Font("Segoe UI", Px(13), GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", Px(12), GraphicsUnit.Pixel);
        int x = Px(70), width = Px(372) - x - Px(34), y = Px(13);

        void Say(string text, Font font, Color color, int lines, int gap)
        {
            if (text.Length == 0)
                return;
            y += gap;
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;
            var one = TextRenderer.MeasureText(g, "Ay", font, Size.Empty, TextFormatFlags.NoPadding).Height;
            var tall = Math.Min(TextRenderer.MeasureText(g, text, font, new Size(width, int.MaxValue), flags).Height, one * lines);
            if (!measure)
                TextRenderer.DrawText(g, text, font, new Rectangle(x, y, width, tall), color, flags);
            y += tall;
        }

        Say(content.Title, bold, ink, 2, 0);
        Say(content.Line, plain, ink, 2, Px(3));
        Say(string.Join("  ·  ", new[] { content.By, content.More }.Where(s => s.Length > 0)), small, muted, 1, Px(4));
        var height = Math.Max(y + Px(13), Px(64));
        if (measure)
            return height;

        using (var side = new SolidBrush(tone))
            g.FillRectangle(side, 0, 0, Px(5), Height);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (content.Picture != null)
            g.DrawImage(content.Picture, new Rectangle(Px(20), Px(15), Px(34), Px(34)));
        using var cross = new Pen(overClose ? ink : muted, Px(1.5)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var c = CloseArea;
        c.Inflate(-Px(9), -Px(9));
        g.DrawLine(cross, c.Left, c.Top, c.Right, c.Bottom);
        g.DrawLine(cross, c.Left, c.Bottom, c.Right, c.Top);
        return height;
    }

    private Rectangle CloseArea => new(Width - Px(32), Px(4), Px(28), Px(28));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Cursor = Cursors.Hand;
        if (overClose == CloseArea.Contains(e.Location))
            return;
        overClose = !overClose;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        var opens = e.Button == MouseButtons.Left && !CloseArea.Contains(e.Location);
        Close();
        if (opens)
            open();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            left.Dispose();
            content.Picture?.Dispose();
        }
        base.Dispose(disposing);
    }

    private const int NotPresent = 1;

    /// <summary>A game, film or presentation on the whole screen: nothing of ours goes over it.</summary>
    public static bool ScreenTaken => State() is 2 or 3 or 4;

    private static int State() => SHQueryUserNotificationState(out var s) == 0 ? s : 5;

    private static bool DarkApps()
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
        catch { return false; }
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
}
