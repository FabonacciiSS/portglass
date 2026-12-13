using Avalonia.Controls;
using Portglass.Adb;

namespace Portglass.App;

/// <summary>
/// Device console: lists what <c>adb devices -l</c> reports and opens one mirror window per
/// device. Keeping this as the entry window is what makes "several phones at once" possible
/// without a second process.
/// </summary>
public partial class ConsoleWindow : Window
{
    private IReadOnlyList<DeviceRow> _rows = Array.Empty<DeviceRow>();
    private int _snapshotTaken;

    public ConsoleWindow()
    {
        InitializeComponent();

        RefreshButton.Click += async (_, _) => await RefreshAsync();
        OpenButton.Click += (_, _) => OpenSelected();
        DeviceList.DoubleTapped += (_, _) => OpenSelected();
        DeviceList.SelectionChanged += (_, _) => UpdateButtons();
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        await RefreshAsync();
        MaybeSnapshot();
    }

    /// <summary>
    /// Debug hook shared with the mirror window: <c>PORTGLASS_SNAPSHOT=&lt;path.png&gt;</c> renders
    /// this window from its own visual tree, which sidesteps PrintWindow artefacts.
    /// </summary>
    private void MaybeSnapshot()
    {
        string? path = Environment.GetEnvironmentVariable("PORTGLASS_SNAPSHOT");
        if (string.IsNullOrEmpty(path) || Interlocked.Exchange(ref _snapshotTaken, 1) != 0)
        {
            return;
        }

        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            try
            {
                var size = new Avalonia.PixelSize(
                    Math.Max(1, (int)Bounds.Width),
                    Math.Max(1, (int)Bounds.Height));

                using var target = new Avalonia.Media.Imaging.RenderTargetBitmap(size, new Avalonia.Vector(96, 96));
                target.Render(this);
                target.Save(path);
            }
            catch
            {
                // diagnostics only
            }
        }, TimeSpan.FromMilliseconds(800));
    }

    private async Task RefreshAsync()
    {
        RefreshButton.IsEnabled = false;
        HintText.Text = "正在扫描设备…";

        try
        {
            string? adbPath = AdbClient.LocateAdb();
            if (adbPath is null)
            {
                HintText.Text = "找不到 adb.exe，请先运行 tools\\fetch-vendor.ps1";
                return;
            }

            var adb = new AdbClient(adbPath);
            IReadOnlyList<AdbDevice> devices = await adb.GetDevicesAsync();

            _rows = devices.Select(d => new DeviceRow(d)).ToList();
            DeviceList.ItemsSource = _rows;

            if (_rows.Count > 0)
            {
                DeviceList.SelectedIndex = 0;
            }

            HintText.Text = devices.Count == 0
                ? "没有设备。请确认已开启 USB 调试并在手机上授权本机。"
                : $"{devices.Count} 台设备";
        }
        catch (Exception ex)
        {
            HintText.Text = $"扫描失败：{ex.Message}";
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        OpenButton.IsEnabled = DeviceList.SelectedItem is DeviceRow { IsOnline: true };
    }

    private void OpenSelected()
    {
        if (DeviceList.SelectedItem is not DeviceRow { IsOnline: true } row)
        {
            return;
        }

        var window = new MainWindow(row.Serial) { Title = $"Portglass — {row.Name}" };
        window.Show();
    }
}

/// <summary>Row model for the device list.</summary>
public sealed class DeviceRow(AdbDevice device)
{
    public string Name { get; } = device.DisplayName;
    public string Serial { get; } = device.Serial;
    public bool IsOnline { get; } = device.IsOnline;
    public string StateText { get; } = device.IsOnline ? "已连接" : device.State;
}
