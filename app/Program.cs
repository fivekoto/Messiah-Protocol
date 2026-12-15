namespace Messiah.App;

internal static class Program
{
    private const string MutexName = @"Local\Messiah.Window";
    private const string ShowEventName = @"Local\Messiah.Window.Show";
    internal static EventWaitHandle? ShowRequest;

    [STAThread]
    private static void Main(string[] args)
    {
        // For outside AI clients: facts over stdin/stdout, no window, no icon.
        if (args.Contains("--mcp"))
        {
            Mcp.Run().GetAwaiter().GetResult();
            return;
        }
        using var mutex = new Mutex(true, MutexName, out var first);
        if (!first)
        {
            // Already running (maybe only as the icon by the clock): ask it to show itself.
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            return;
        }
        ShowRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(startHidden: args.Contains("--tray")));
    }
}
