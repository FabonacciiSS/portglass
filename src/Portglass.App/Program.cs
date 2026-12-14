using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Threading;

namespace Portglass.App;

[SupportedOSPlatform("windows")]
internal static class Program
{
    private const string MutexName = @"Local\Portglass.SingleInstance";
    private const string ActivateEventName = @"Local\Portglass.Activate";

    private static EventWaitHandle? _activation;

    [STAThread]
    public static void Main(string[] args)
    {
        // One process per user session. A second launch hands the request to the running
        // instance and exits, instead of adding a second window, tray icon and adb session.
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirstInstance);

        if (!isFirstInstance)
        {
            SignalRunningInstance();
            return;
        }

        _activation = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        StartActivationListener();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static void SignalRunningInstance()
    {
        // The first instance may still be starting; retry briefly before giving up.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out EventWaitHandle? existing))
            {
                existing.Set();
                existing.Dispose();
                return;
            }

            Thread.Sleep(100);
        }
    }

    private static void StartActivationListener()
    {
        var thread = new Thread(() =>
        {
            while (_activation!.WaitOne())
            {
                Dispatcher.UIThread.Post(() =>
                    (Application.Current as App)?.ActivateConsole());
            }
        })
        {
            IsBackground = true,
            Name = "Portglass activate",
        };

        thread.Start();
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
