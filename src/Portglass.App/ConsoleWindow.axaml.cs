using Avalonia.Controls;
using Portglass.Adb;
using Portglass.Core.Settings;

namespace Portglass.App;

/// <summary>
/// Device console: lists what <c>adb devices -l</c> reports and opens one mirror window per
/// device. Keeping this as the entry window is what makes "several phones at once" possible
/// without a second process.
/// </summary>
public partial class ConsoleWindow : Window
{
    private readonly SettingsStore _store = new(SettingsStore.DefaultPath);
    private IReadOnlyList<DeviceRow> _rows = Array.Empty<DeviceRow>();
    private PortglassSettings _settings = new();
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
        _settings = _store.Load();
        await RefreshAsync();
        MaybeSnapshot();
    }

    private async Task RefreshAsync()
    {
        RefreshButton.IsEnabled = false;
        HintText.Text = "正在准备运行环境…";

        try
        {
            // The single-file build unpacks adb/FFmpeg on first launch; keep that off the UI
            // thread so the window stays responsive.
            await Task.Run(Portglass.Core.RuntimeAssets.EnsureReady);

            HintText.Text = "正在扫描设备…";
            string? adbPath = AdbClient.LocateAdb();
            if (adbPath is null)
            {
                HintText.Text = "找不到 adb.exe，请先运行 tools\\fetch-vendor.ps1";
                return;
            }

            var adb = new AdbClient(adbPath);
            IReadOnlyList<AdbDevice> devices = await adb.GetDevicesAsync();
            devices = await RestoreWirelessAsync(adb, devices);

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

    /// <summary>
    /// Two recovery paths for cable-free use:
    /// 1. nothing is online → try the endpoints we connected to before;
    /// 2. a phone we already set up for wireless is plugged in (it rebooted, or adbd dropped
    ///    back to USB) → re-run tcpip + connect silently.
    /// </summary>
    private async Task<IReadOnlyList<AdbDevice>> RestoreWirelessAsync(AdbClient adb, IReadOnlyList<AdbDevice> devices)
    {
        if (!devices.Any(d => d.IsOnline) && _settings.KnownEndpoints.Count > 0)
        {
            bool connected = false;
            foreach (string endpoint in _settings.KnownEndpoints.ToList())
            {
                // Probe the port first: "adb connect" has a long internal timeout and would
                // otherwise stall startup for ~20 s per dead endpoint.
                if (!await IsReachableAsync(endpoint, TimeSpan.FromMilliseconds(1200)).ConfigureAwait(true))
                {
                    continue;
                }

                HintText.Text = $"尝试无线连接 {endpoint} …";
                try
                {
                    if (await adb.ConnectAsync(endpoint))
                    {
                        connected = true;
                        break;
                    }
                }
                catch
                {
                    // try the next remembered endpoint
                }
            }

            if (connected)
            {
                devices = await adb.GetDevicesAsync();
            }
        }

        bool hasNetworkDevice = devices.Any(d => d.IsOnline && d.Serial.Contains(':'));
        if (hasNetworkDevice)
        {
            return devices;
        }

        foreach (AdbDevice usb in devices.Where(d => d.IsOnline && !d.Serial.Contains(':')))
        {
            if (!_settings.PrefersWireless(usb.Serial))
            {
                continue;
            }

            string? ip = await adb.GetWifiIpAsync(usb.Serial);
            if (ip is null)
            {
                continue;
            }

            try
            {
                HintText.Text = $"为 {usb.DisplayName} 恢复无线调试…";
                await adb.EnableTcpipAsync(usb.Serial, 5555);
                await Task.Delay(1200);

                string endpoint = $"{ip}:5555";
                if (await IsReachableAsync(endpoint, TimeSpan.FromMilliseconds(1200)).ConfigureAwait(true) &&
                    await adb.ConnectAsync(endpoint))
                {
                    _settings.RememberEndpoint(endpoint);
                    _store.Save(_settings);
                    devices = await adb.GetDevicesAsync();
                }
            }
            catch
            {
                // best effort; the USB device is still usable
            }

            break;
        }

        return devices;
    }

    private void UpdateButtons()
    {
        OpenButton.IsEnabled = DeviceList.SelectedItem is DeviceRow { IsOnline: true };
    }

    /// <summary>Fast TCP probe so a dead endpoint costs milliseconds, not adb's 20 s timeout.</summary>
    private static async Task<bool> IsReachableAsync(string endpoint, TimeSpan timeout)
    {
        int colon = endpoint.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(endpoint[(colon + 1)..], out int port))
        {
            return false;
        }

        string host = endpoint[..colon];

        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var cts = new CancellationTokenSource(timeout);
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private void OpenSelected()
    {
        if (DeviceList.SelectedItem is not DeviceRow { IsOnline: true } row)
        {
            return;
        }

        if (row.Serial.Contains(':'))
        {
            _settings.RememberEndpoint(row.Serial);
            _settings.LastSerial = row.Serial;
            _store.Save(_settings);
        }

        var window = new MainWindow(row.Serial) { Title = $"Portglass — {row.Name}" };
        window.Show();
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
}

/// <summary>Row model for the device list.</summary>
public sealed class DeviceRow(AdbDevice device)
{
    public string Name { get; } = device.DisplayName;
    public string Serial { get; } = device.Serial;
    public bool IsOnline { get; } = device.IsOnline;
    public string StateText { get; } = device.IsOnline ? "已连接" : device.State;
}
