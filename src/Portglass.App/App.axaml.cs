using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace Portglass.App;

public partial class App : Application
{
    private TrayIcon? _tray;
    private ConsoleWindow? _console;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Closing the console keeps Portglass in the tray, like a normal desktop utility;
            // Quit is an explicit action.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            ShowConsole(desktop);
            CreateTray(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void ShowConsole(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_console is { IsVisible: true })
        {
            _console.Activate();
            return;
        }

        _console = new ConsoleWindow();
        _console.Closed += (_, _) => _console = null;
        _console.Show();
    }

    private void CreateTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            _tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Portglass/assets/app.ico"))),
                ToolTipText = "Portglass",
                IsVisible = true,
            };

            var open = new NativeMenuItem("打开控制台");
            open.Click += (_, _) => ShowConsole(desktop);

            var quit = new NativeMenuItem("退出");
            quit.Click += (_, _) => desktop.Shutdown();

            var menu = new NativeMenu();
            menu.Items.Add(open);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(quit);
            _tray.Menu = menu;

            _tray.Clicked += (_, _) => ShowConsole(desktop);

            TrayIcon.SetIcons(this, new TrayIcons { _tray });
        }
        catch
        {
            // No tray support (some shells): the console window still works.
        }
    }
}
