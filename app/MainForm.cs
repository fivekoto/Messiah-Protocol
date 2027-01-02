using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Messiah.App;

/// <summary>
/// The Messiah window: the screens (HTML in the ui folder, shown with WebView2), the icon by the clock and
/// notifications. It has no rights of its own: everything comes from the guard through CoreClient.
/// </summary>
internal sealed class MainForm : Form
{
    private const string Host = "messiah.app";
    // The screens exist only while the window is open: hidden by the clock, Messiah holds no browser engine.
    private WebView2? web;
    private long openWhenReady;
    private readonly CoreClient core = new();
    private Advisor? advisor;
    private Advisor Ai => advisor ??= new Advisor(core);
    private readonly NotifyIcon tray = new();
    private readonly System.Windows.Forms.Timer poll = new() { Interval = 3000 };
    private readonly System.Windows.Forms.Timer idleTimer = new() { Interval = 30000 };
    private readonly string settingsFile = Speech.SettingsFile;
    private JsonObject settings = new();
    private long lastSeenId = -1;
    private long balloonSignal;
    private readonly Popups popups = new();
    private string? notifyMode;
    private bool balloonUpdate;
    private string? updateShown;
    private DateTime ownFileStamp;
    // Taken at start: once the guard renames the running file, Environment.ProcessPath follows it to the old name.
    private static readonly string? OwnPath = Environment.ProcessPath;
    private string trayState = "";
    private bool exiting;
    private bool ready;
    private readonly bool startHidden;

    public MainForm(bool startHidden)
    {
        this.startHidden = startHidden;
        Text = "Messiah";
        Size = new Size(1200, 800);
        MinimumSize = new Size(880, 600);
        StartPosition = FormStartPosition.CenterScreen;
        // Its normal size stays 1200x800 for when it is restored; it opens at full size.
        if (!startHidden)
            WindowState = FormWindowState.Maximized;
        LoadSettings();
        Icon = MakeIcon("ok");

        tray.Icon = MakeIcon("ok");
        tray.Text = "Messiah";
        tray.Visible = true;
        tray.DoubleClick += (_, _) => ShowWindow();
        openNotified = OpenNotified;
        tray.BalloonTipClicked += (_, _) => OpenNotified();
        void OpenNotified()
        {
            if (balloonUpdate && web?.CoreWebView2 != null)
                Push(new JsonObject { ["type"] = "openUpdate" });
            else if (balloonUpdate)
                openWhenReady = -1; // -1: the update screen
            else if (balloonSignal > 0 && web?.CoreWebView2 != null)
                Push(new JsonObject { ["type"] = "open", ["id"] = balloonSignal });
            else if (balloonSignal > 0)
                openWhenReady = balloonSignal; // the screens ask for it once they are loaded
            ShowWindow();
        }
        BuildTrayMenu();

        poll.Tick += async (_, _) => await Poll();
        idleTimer.Tick += async (_, _) => await ReportIdle();
        Load += async (_, _) => { await Start(); await OpenScreens(); };
        FormClosing += (_, e) =>
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; // closing the window keeps the icon by the clock; the guard runs on regardless
                Hide();
                CloseScreens();
                advisor?.Closed();
            }
        };
        new Thread(() =>
        {
            while (Program.ShowRequest!.WaitOne())
                BeginInvoke(ShowWindow);
        }) { IsBackground = true }.Start();
    }

    protected override void SetVisibleCore(bool value)
    {
        // Started at sign-in with --tray: only the icon by the clock, no window.
        if (startHidden && !IsHandleCreated)
        {
            CreateHandle();
            value = false;
            _ = Start();
        }
        base.SetVisibleCore(value);
    }

    private static string T(string bg, string en) => Speech.Language == "en" ? en : bg;

    private void BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(T("Отвори Messiah", "Open Messiah"), null, (_, _) => ShowWindow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(T("Затвори прозореца (пазачът продължава)", "Close the window (the guard keeps running)"), null, (_, _) =>
        {
            exiting = true;
            tray.Visible = false;
            Application.Exit();
        });
        tray.ContextMenuStrip?.Dispose();
        tray.ContextMenuStrip = menu;
    }

    private async void ShowWindow()
    {
        // Opened from the icon (or at the first start): full size. Already open: brought to the front as it is.
        if (!Visible || WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Maximized;
        Show();
        Activate();
        popups.Clear();
        _ = core.Call("update.opened", null); // the guard decides whether to ask; the next look at it shows the answer
        await OpenScreens();
    }

    /// <summary>The light part that always runs: the icon, a look at the guard every few seconds, idle time.</summary>
    private async Task Start()
    {
        if (ready)
            return;
        ready = true;
        poll.Start();
        idleTimer.Start();
        await ReportIdle();
        await Poll();
        if (!Visible)
            TrimMemory();
    }

    private void CloseScreens()
    {
        if (web == null)
            return;
        Controls.Remove(web);
        web.Dispose(); // ends the browser engine processes and gives their memory back
        web = null;
        TrimMemory();
    }

    private async Task OpenScreens()
    {
        if (web != null)
            return;
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(246, 245, 241) };
        web = view;
        Controls.Add(view);
        try
        {
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Messiah", "WebView");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await view.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            CloseScreens();
            MessageBox.Show(T("Прозорецът не може да се покаже: липсва Microsoft Edge WebView2.\n\n", "The window cannot be shown: Microsoft Edge WebView2 is missing.\n\n") + ex.Message, "Messiah");
            return;
        }
        if (web != view)
            return; // closed again while it was loading
        var w = view.CoreWebView2;
        w.Settings.AreDevToolsEnabled = false;
        w.Settings.AreDefaultContextMenusEnabled = false;
        w.Settings.IsStatusBarEnabled = false;
        w.Settings.AreBrowserAcceleratorKeysEnabled = false;
        w.Settings.IsGeneralAutofillEnabled = false;
        w.Settings.IsPasswordAutosaveEnabled = false;
        w.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Deny);
        // Only Messiah's own pages, never anything from the internet.
        w.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase))
                e.Cancel = true;
        };
        w.NewWindowRequested += (_, e) => e.Handled = true;
        w.WebMessageReceived += async (_, e) => await OnMessage(e.TryGetWebMessageAsString());
        // The screens are Messiah's own files: never an old copy from the browser cache (after an update).
        try { await w.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); } catch { }
        if (web != view)
            return;
        w.Navigate($"https://{Host}/index.html");
    }

    // --- Messages from the screens ------------------------------------------------------------------

    private async Task OnMessage(string? text)
    {
        JsonObject req;
        try { req = JsonNode.Parse(text ?? "")!.AsObject(); }
        catch { return; }
        var id = req["id"]?.DeepClone();
        var op = req["op"]?.GetValue<string>() ?? "";
        var args = req["args"];
        JsonObject reply;
        if (op.StartsWith("ai."))
        {
            try { reply = new JsonObject { ["ok"] = true, ["data"] = await AiOp(op, args as JsonObject ?? new JsonObject()) }; }
            catch (Exception ex) { reply = new JsonObject { ["ok"] = false, ["error"] = ex.Message }; }
        }
        else if (op.StartsWith("app."))
        {
            try { reply = new JsonObject { ["ok"] = true, ["data"] = Local(op, args as JsonObject ?? new JsonObject()) }; }
            catch (Exception ex) { reply = new JsonObject { ["ok"] = false, ["error"] = ex.Message }; }
        }
        else
        {
            reply = await core.Call(op, args);
            if (reply["ticket"]?.GetValue<string>() is { } ticket)
                reply = await Confirm(ticket);
        }
        reply["id"] = id;
        reply["type"] = "reply";
        Push(reply);
    }

    /// <summary>The change weakens the protection: Windows asks for administrator rights, then the guard makes it.</summary>
    private async Task<JsonObject> Confirm(string ticket)
    {
        try
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "Core", "Messiah.Core.exe");
            // Not on the window's own thread: the question of Windows can stay open for long.
            using var asked = await Task.Run(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "confirm " + ticket)
                { UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden }));
            if (asked != null)
                await asked.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // "No": the guard says it was not confirmed
        catch (Exception ex)
        {
            return new JsonObject { ["ok"] = false, ["error"] = ex.Message };
        }
        return await core.Call("confirmed", new JsonObject { ["ticket"] = ticket });
    }

    /// <summary>The advisor's settings and questions.</summary>
    private async Task<JsonNode?> AiOp(string op, JsonObject args)
    {
        switch (op)
        {
            case "ai.settings":
                return Ai.Settings();
            case "ai.change":
                Ai.Change(args);
                return Ai.Settings();
            case "ai.home":
                return await Ai.Home();
            case "ai.fetch":
                return Ai.State();
            case "ai.use":
                Ai.UseFile(args["file"]?.GetValue<string>() ?? "");
                return true;
            case "ai.get":
                Ai.Get(args["id"]?.GetValue<string>() ?? "");
                return true;
            case "ai.delete":
                await Ai.Delete(args["file"]?.GetValue<string>() ?? "", args["id"]?.GetValue<string>() ?? "");
                return true;
            case "ai.getStop":
                Ai.StopGet();
                return true;
            case "ai.letGo":
                return await Ai.LetGo();
            case "ai.memory":
                return Ai.InMemory();
            case "ai.pick":
                using (var dialog = new OpenFileDialog { Title = Say("Избери модел"), Filter = Say("Модели") + " (*.gguf)|*.gguf" })
                    return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            case "ai.chat":
                return await Ai.Ask(args["text"]?.GetValue<string>() ?? "", args["about"] as JsonObject, what => Push(new JsonObject { ["type"] = "step", ["what"] = what }), live => Push(new JsonObject { ["type"] = "live", ["live"] = live }));
            case "ai.stop":
                Ai.Stop();
                return true;
            case "ai.forget":
                Ai.Forget();
                return true;
            default:
                throw new InvalidOperationException("unknown " + op);
        }
    }

    private JsonNode? Local(string op, JsonObject args)
    {
        switch (op)
        {
            case "app.settings":
                var shown = settings.DeepClone();
                shown["lang"] = Speech.Language;
                return shown;
            case "app.takeOpen":
                var open = openWhenReady;
                openWhenReady = 0;
                return open == -1 ? "update" : open;
            case "app.setLang":
                Speech.Language = args["lang"]?.GetValue<string>() ?? "bg";
                settings["lang"] = Speech.Language;
                SaveSettings();
                BuildTrayMenu();
                return true;
            case "app.setLook":
                settings["look"] = args["look"]?.GetValue<string>() == "menu" ? "menu" : "picture";
                SaveSettings();
                return true;
            case "app.pickFolder":
                using (var dialog = new FolderBrowserDialog { UseDescriptionForTitle = true, Description = T("Избери папка за защита", "Choose a folder to guard") })
                    return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
            case "app.pickProgram":
                using (var dialog = new OpenFileDialog { Title = T("Избери програма", "Choose a program"), Filter = T("Програми", "Programs") + " (*.exe)|*.exe",
                           InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
                    return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            case "app.openFileCheckPage":
                // Fixed addresses only: the pages cannot make the window open anything else.
                var print = args["sha"]?.GetValue<string>() ?? "";
                var page = print.Length == 64 && print.All(char.IsAsciiHexDigit) ? "file/" + print
                    : args["join"]?.GetValue<bool>() == true ? "join-us" : "my-apikey";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.virustotal.com/gui/" + page) { UseShellExecute = true });
                return true;
            case "app.openLeakPage":
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://haveibeenpwned.com/") { UseShellExecute = true });
                return true;
            case "app.sampleNotice":
                balloonSignal = 0;
                balloonUpdate = false;
                Notify(new("later", T("editor.exe влезе в защитена папка", "editor.exe entered a guarded folder"), T("Отвори договор.pdf. Това е само пример.", "Opened contract.pdf. This is only an example."), "", "", null), "");
                return true;
            case "app.icon":
                return IconOf(args["path"]?.GetValue<string>() ?? "");
            case "app.showInFolder":
                var path = args["path"]?.GetValue<string>() ?? "";
                if (File.Exists(path) || Directory.Exists(path))
                    System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
                return true;
            default:
                throw new InvalidOperationException("unknown " + op);
        }
    }

    /// <summary>A program's own icon, for the start page. Only programs on this computer's own drives are opened.</summary>
    private static string? IconOf(string path)
    {
        using var picture = PictureOf(path);
        if (picture == null)
            return null;
        using var png = new MemoryStream();
        picture.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(png.ToArray());
    }

    private static Bitmap? PictureOf(string path)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.Length < 4 || path[1] != ':' ||
            new DriveInfo(path[..1]).DriveType != DriveType.Fixed || !File.Exists(path))
            return null;
        try
        {
            using var icon = Icon.ExtractIcon(path, 0, 48);
            return icon?.ToBitmap();
        }
        catch { return null; } // no icon, or no right to read it: the page draws its own
    }

    /// <summary>A minimized window draws nothing.</summary>
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        var shown = WindowState != FormWindowState.Minimized;
        if (shown == drawing)
            return;
        drawing = shown;
        Push(new JsonObject { ["type"] = "shown", ["on"] = shown });
    }

    private bool drawing = true;

    private void Push(JsonObject message)
    {
        if (web?.CoreWebView2 != null)
            web.CoreWebView2.PostWebMessageAsString(message.ToJsonString());
    }

    // --- Watching for new signals ------------------------------------------------------------------------

    private async Task Poll()
    {
        var status = await core.Call("status", null);
        if (HandOverToNewWindow(status["data"]?["version"]?.GetValue<string>()))
            return;
        if (status["ok"]?.GetValue<bool>() != true)
        {
            SetTray("off", T("Messiah: пазачът не отговаря", "Messiah: the guard does not answer"));
            Push(new JsonObject { ["type"] = "offline" });
            return;
        }
        var s = status["data"]!;
        if (s["update"]?.GetValue<string>() is { } newVersion && newVersion != updateShown)
        {
            updateShown = newVersion;
            balloonUpdate = true;
            Notify(new("info", T($"Нова версия на Messiah: {newVersion}", $"New version of Messiah: {newVersion}"),
                T("Натисни, за да видиш какво е новото и да я инсталираш.", "Click to see what is new and install it."), "", "", null), "");
            Push(new JsonObject { ["type"] = "changed" }); // an open window shows it too
        }
        var red = s["red"]!.GetValue<long>();
        var yellow = s["yellow"]!.GetValue<long>();
        var lastId = s["lastId"]!.GetValue<long>();
        SetTray(red > 0 ? "red" : yellow > 0 ? "yellow" : s["watching"]?.GetValue<bool>() == false ? "off" : "ok",
            red + yellow == 0 ? T("Messiah: всичко е наред", "Messiah: all is well")
                              : T($"Messiah: {red + yellow} неща искат внимание", $"Messiah: {red + yellow} things need attention"));

        if (s["notify"]?.GetValue<string>() is var mode && mode != notifyMode)
        {
            notifyMode = mode;
            popups.Clear();
        }
        if (lastSeenId < 0)
        {
            lastSeenId = lastId; // no flood of old signals when the window starts
            return;
        }
        var items = new List<Popups.Item>();
        if (lastId > lastSeenId)
        {
            var fresh = await core.Call("signals", new JsonObject { ["after"] = lastSeenId, ["limit"] = 200, ["min"] = 1 });
            lastSeenId = lastId;
            Push(new JsonObject { ["type"] = "changed" });
            foreach (var x in fresh["data"] as JsonArray ?? new JsonArray())
                items.Add(new(x!["id"]!.GetValue<long>(), x["severity"]!.GetValue<long>(), x["popup"]?.GetValue<string>() ?? "now",
                    x["title"]!.GetValue<string>(), x["what"]?.GetValue<string>() ?? "", x["kind"]?.GetValue<string>() ?? "",
                    x["process"]?.GetValue<string>() ?? "", x["image"]?.GetValue<string>() ?? ""));
        }
        if (popups.Next(items, Environment.TickCount64) is not { } popup)
            return;
        balloonSignal = popup.Top.Id;
        balloonUpdate = false;
        var (title, line, by, more) = PopupWords.Words(popup, Speech.Language == "en");
        Notify(new(PopupWords.Level(popup.Top), title, line, by, more, null), popup.Top.Image);
    }

    private Notice? notice;
    private readonly Action openNotified;

    /// <summary>Messiah's own, silent. Over a full screen game or film it is left to Windows, which keeps it for later.</summary>
    private void Notify(Notice.Content what, string image)
    {
        if (Notice.ScreenTaken)
        {
            tray.ShowBalloonTip(10000, Cut(what.Title, 62), Cut(what.Line.Length > 0 ? what.Line : what.Title, 250), ToolTipIcon.None);
            return;
        }
        notice?.Close();
        var picture = PictureOf(image);
        using var own = picture == null ? MakeIcon(what.Level switch { "now" => "red", "later" => "yellow", _ => "ok" }) : null;
        var shown = new Notice(what with { Picture = picture ?? own!.ToBitmap() }, openNotified);
        shown.FormClosed += (_, _) => { if (notice == shown) notice = null; };
        notice = shown;
        shown.Show();
    }

    /// <summary>
    /// After an update the guard has put a newer Messiah.exe in place of this one (the running file was only
    /// renamed). Start the new window and leave; it waits until this one is gone.
    /// The file's own version cannot tell: Windows answers with the version of the file this window was loaded
    /// from, because it still goes by that name. So: the file has changed since this window started, and the
    /// guard (updated together with it) is newer than this window.
    /// </summary>
    private bool HandOverToNewWindow(string? guardVersion)
    {
        try
        {
            var exe = OwnPath;
            if (exe == null || !File.Exists(exe))
                return false;
            var stamp = File.GetLastWriteTimeUtc(exe);
            if (ownFileStamp == default)
                ownFileStamp = stamp; // the file this window started from
            if (stamp == ownFileStamp)
                return false;
            var mine = typeof(MainForm).Assembly.GetName().Version;
            if (mine == null || !Version.TryParse(guardVersion, out var guard) || guard <= new Version(mine.Major, mine.Minor, Math.Max(0, mine.Build)))
                return false;
            var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
            if (!Visible)
                start.ArgumentList.Add("--tray");
            start.ArgumentList.Add("--after");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            try
            {
                System.Diagnostics.Process.Start(start);
            }
            catch
            {
                return false; // still being written: try again at the next look
            }
            exiting = true;
            tray.Visible = false;
            Application.Exit();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string Cut(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private void SetTray(string state, string text)
    {
        tray.Text = Cut(text, 63);
        if (state == trayState)
            return;
        trayState = state;
        var old = tray.Icon;
        tray.Icon = MakeIcon(state);
        old?.Dispose();
    }

    // --- "While you were away": how long since mouse or keyboard ----------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size; public uint Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>A game, a film or a presentation on the full screen: you are there, also without touching anything.</summary>
    private static bool FullScreen() => SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;

    private async Task ReportIdle()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info))
            return;
        var seconds = (uint)Environment.TickCount - info.Time;
        await core.Call("idle", new JsonObject { ["seconds"] = seconds / 1000, ["full"] = FullScreen() });
    }

    // --- Small things ------------------------------------------------------------------------------------------

    private void LoadSettings()
    {
        try { settings = JsonNode.Parse(File.ReadAllText(settingsFile))!.AsObject(); }
        catch { settings = new JsonObject(); }
    }

    private void SaveSettings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
        File.WriteAllText(settingsFile, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>A shield; its colour says the state: green fine, yellow/red something to see, gray guard not answering.</summary>
    private static Icon MakeIcon(string state)
    {
        var color = state switch
        {
            "red" => Color.FromArgb(200, 55, 45),
            "yellow" => Color.FromArgb(214, 158, 30),
            "off" => Color.FromArgb(130, 130, 130),
            _ => Color.FromArgb(46, 125, 90),
        };
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            path.AddLines(new[] { new PointF(16, 2), new PointF(28, 6), new PointF(28, 15) });
            path.AddBezier(28, 15, 28, 23, 22, 28, 16, 30);
            path.AddBezier(16, 30, 10, 28, 4, 23, 4, 15);
            path.AddLines(new[] { new PointF(4, 15), new PointF(4, 6) });
            path.CloseFigure();
            using var fill = new SolidBrush(color);
            g.FillPath(fill, path);
            using var pen = new Pen(Color.White, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            if (state is "red" or "yellow")
            {
                g.DrawLine(pen, 16, 9, 16, 18);
                g.FillEllipse(Brushes.White, 14.4f, 21.5f, 3.2f, 3.2f);
            }
            else
                g.DrawLines(pen, new[] { new PointF(10, 16), new PointF(14.5f, 20.5f), new PointF(22, 11) });
        }
        var h = bmp.GetHicon();
        using var temp = Icon.FromHandle(h);
        var icon = (Icon)temp.Clone();
        DestroyIcon(h);
        return icon;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr h);

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    /// <summary>Hidden by the clock: give back the memory the screens used.</summary>
    private static void TrimMemory()
    {
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tray.Visible = false;
            tray.Dispose();
            poll.Dispose();
            idleTimer.Dispose();
            core.Dispose();
            CloseScreens();
        }
        base.Dispose(disposing);
    }
}
