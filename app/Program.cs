namespace Messiah.App;

internal static class Program
{
    private const string MutexName = @"Local\Messiah.Window";
    private const string ShowEventName = @"Local\Messiah.Window.Show";
    internal static EventWaitHandle? ShowRequest;

    [STAThread]
    private static void Main(string[] args)
    {
        // Other AI programs could ask Messiah until 2.0.13. One that still tries gets nothing, and no window either.
        if (args.Contains("--mcp"))
            return;
        // From Installed apps: ask, then let the guard remove Messiah (as administrator).
        if (args.Contains("--uninstall"))
        {
            ApplicationConfiguration.Initialize();
            Uninstall.Run();
            return;
        }
        // Started by the old window after an update: wait until it is gone, so the mutex is free.
        var after = Array.IndexOf(args, "--after");
        if (after >= 0 && after + 1 < args.Length && int.TryParse(args[after + 1], out var oldPid))
        {
            try { System.Diagnostics.Process.GetProcessById(oldPid).WaitForExit(15000); } catch { }
        }
        using var mutex = new Mutex(true, MutexName, out var first);
        if (!first)
        {
            // Already running (maybe only as the icon by the clock): ask it to show itself.
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            return;
        }
        ShowRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        Task.Run(() => { try { Advisor.ForgetCloud(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } });
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(startHidden: args.Contains("--tray")));
    }
}
