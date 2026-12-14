using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Portglass.Adb;
using Portglass.Core;
using Portglass.Core.Protocol;
using Portglass.Media;

namespace Portglass.App;

public partial class MainWindow : Window
{
    private readonly MirrorController _controller = new();
    private WriteableBitmap? _bitmap;
    private DecodedFrame? _pending;
    private int _renderQueued;
    private int _snapshotTaken;
    private bool _touchDown;
    private DateTime _statusHoldUntil;
    private bool _hotspotStarted;
    private string? _hotspotEndpoint;
    private readonly System.Text.StringBuilder _pin = new();

    private readonly string? _serial;
    private readonly Portglass.Core.Settings.SettingsStore _store =
        new(Portglass.Core.Settings.SettingsStore.DefaultPath);
    private bool _placementRestored;

    /// <summary>Parameterless ctor for the XAML loader.</summary>
    public MainWindow() : this(null)
    {
    }

    public MainWindow(string? serial)
    {
        _serial = serial;
        InitializeComponent();
        ApplyWindowIcon();

        _controller.FrameDecoded += OnFrameDecoded;
        _controller.StatusChanged += OnStatusChanged;
        _controller.RemoteClipboardReceived += OnRemoteClipboard;
        _controller.LockChanged += OnLockChanged;

        VideoImage.PointerPressed += OnPointerPressed;
        VideoImage.PointerMoved += OnPointerMoved;
        VideoImage.PointerReleased += OnPointerReleased;
        VideoImage.PointerWheelChanged += OnPointerWheelChanged;

        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => _controller.ReleaseHidKeys();

        BackButton.Click += (_, _) => SendKey(AndroidKeycode.Back);
        HomeButton.Click += (_, _) => SendKey(AndroidKeycode.Home);
        RecentsButton.Click += (_, _) => SendKey(AndroidKeycode.AppSwitch);
        WirelessButton.Click += async (_, _) => await SwitchToWirelessAsync();

        FilesButton.Click += async (_, _) => await ShowPullFilesAsync();
    }

    private ControlMessageWriter? Control => _controller.Control;

    private void ApplyWindowIcon()
    {
        try
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Portglass/assets/app.ico")));
        }
        catch
        {
            // An icon is cosmetic; never block startup on it.
        }
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        RestorePlacement();
        Focus();

        if (Environment.GetEnvironmentVariable("PORTGLASS_FORCE_LOCK") == "1")
        {
            LockOverlay.IsVisible = true;
        }

        MaybeSnapshot();

        try
        {
            await _controller.StartAsync(_serial);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        SavePlacement();
        base.OnClosed(e);
        await _controller.DisposeAsync();

        if (_hotspotEndpoint is not null)
        {
            // Drop the transport before the hotspot goes away, otherwise adb keeps listing it
            // as an offline device forever.
            if (AdbClient.LocateAdb() is { } adbPath)
            {
                await new AdbClient(adbPath).DisconnectAsync(_hotspotEndpoint);
            }

            _hotspotEndpoint = null;
        }

        if (_hotspotStarted)
        {
            // Dropping the hotspot is also what sends the phone back to its own network.
            _hotspotStarted = false;
            await Hotspot.StopAsync();
        }
    }

    private void RestorePlacement()
    {
        Portglass.Core.Settings.WindowPlacement? placement = _store.Load().GetPlacement(_serial);
        if (placement is null || placement.Width < 200 || placement.Height < 200)
        {
            return;
        }

        Width = placement.Width;
        Height = placement.Height;

        // Only restore the position when it still lands on a screen; monitors come and go.
        if (Screens.ScreenFromPoint(new PixelPoint((int)placement.X, (int)placement.Y)) is not null)
        {
            Position = new PixelPoint((int)placement.X, (int)placement.Y);
        }

        _placementRestored = true;
    }

    private void SavePlacement()
    {
        if (_serial is null)
        {
            return;
        }

        try
        {
            var settings = _store.Load();
            settings.RememberPlacement(_serial, new Portglass.Core.Settings.WindowPlacement
            {
                X = Position.X,
                Y = Position.Y,
                Width = Width,
                Height = Height,
            });
            _store.Save(settings);
        }
        catch
        {
            // geometry is a convenience, never fatal
        }
    }

    private void OnStatusChanged(MirrorStatus status)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // A one-off message (a failed wireless switch, say) must stay readable instead of
            // being replaced by the next frame counter a few hundred milliseconds later.
            if (DateTime.UtcNow < _statusHoldUntil)
            {
                return;
            }

            StatusText.Text = status.Message;
        });
    }

    /// <summary>
    /// Shows a one-off message in the status slot and keeps the stream stats from
    /// overwriting it. <paramref name="detail"/> goes into the tooltip because the slot is
    /// one trimmed line.
    /// </summary>
    private void ShowStatus(string message, string? detail = null)
    {
        StatusText.Text = message;
        ToolTip.SetTip(StatusText, detail ?? message);
        _statusHoldUntil = DateTime.UtcNow.AddSeconds(8);
    }

    private void OnLockChanged(bool locked)
    {
        Dispatcher.UIThread.Post(() =>
        {
            LockOverlay.IsVisible = locked;

            if (!locked)
            {
                _pin.Clear();
                UpdatePinDots();
            }
        });
    }

    private void UpdatePinDots()
    {
        PinDots.Text = _pin.Length == 0 ? "请输入 PIN" : new string('●', _pin.Length);
        PinDots.Foreground = _pin.Length == 0
            ? Avalonia.Media.Brush.Parse("#5c6169")
            : Avalonia.Media.Brush.Parse("#e8eaed");

        PinHint.Text = _pin.Length == 0
            ? "解锁后画面会自动恢复"
            : $"{_pin.Length} 位 · 点 ↵ 或按回车解锁";
    }

    /// <summary>
    /// A physical keyboard at the lock screen usually makes Android reveal the PIN entry; the
    /// screen alone often only shows the clock until it is swiped.
    /// </summary>
    private void OnRevealKeypadClick(object? sender, RoutedEventArgs e)
    {
        if (!_controller.HidReady)
        {
            PinHint.Text = "虚拟键盘不可用，请在手机上解锁";
            return;
        }

        _controller.SendHidKey(0, HidKeyboard.Usage.Enter);
        PinHint.Text = "已尝试唤出手机键盘，看上方画面是否出现 PIN 输入";
    }

    /// <summary>On-screen keypad for the lock panel: the phone's own keypad is not capturable.</summary>
    private void OnPinKeyClick(object? sender, RoutedEventArgs e)
    {
        AppLog.Info($"pin key clicked: {(sender as Button)?.Tag}");

        if (sender is not Button { Tag: string tag } || !_controller.HidReady)
        {
            return;
        }

        switch (tag)
        {
            case "back":
                if (_pin.Length > 0)
                {
                    _pin.Length--;
                }

                _controller.SendHidKey(0, HidKeyboard.Usage.Backspace);
                break;

            case "enter":
                _controller.SendHidKey(0, HidKeyboard.Usage.Enter);
                _pin.Clear();
                UpdatePinDots();
                PinHint.Text = "已发送，等待解锁…";
                return;

            case var digit when int.TryParse(digit, out int value):
                if (_pin.Length < 32)
                {
                    _pin.Append('*');
                }

                // Press and release: without the release, clicking the same digit twice
                // produces an identical HID report and the phone sees only one keypress.
                _controller.SendHidKey(0, HidKeyboard.Usage.Digit(value));
                _controller.ReleaseHidKeys();
                break;
        }

        UpdatePinDots();
    }

    /// <summary>The phone's clipboard changed; mirror it onto this computer.</summary>
    private void OnRemoteClipboard(string text)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null && !string.IsNullOrEmpty(text))
                {
                    await clipboard.SetTextAsync(text);
                }
            }
            catch
            {
                // clipboard access can fail if another process holds it; not fatal
            }
        });
    }

    // ---------------------------------------------------------------- rendering

    /// <summary>
    /// Frames arrive far faster than the UI can present them. Keep only the newest one and
    /// let a single queued post drain it — this is what keeps latency flat instead of growing
    /// a backlog.
    /// </summary>
    private void OnFrameDecoded(DecodedFrame frame)
    {
        Volatile.Write(ref _pending, frame);

        if (Interlocked.Exchange(ref _renderQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(RenderPending);
        }
    }

    private void RenderPending()
    {
        try
        {
            DecodedFrame? frame = Interlocked.Exchange(ref _pending, null);
            if (frame is not null)
            {
                Present(frame);
            }
        }
        finally
        {
            Volatile.Write(ref _renderQueued, 0);

            if (Volatile.Read(ref _pending) is not null &&
                Interlocked.Exchange(ref _renderQueued, 1) == 0)
            {
                Dispatcher.UIThread.Post(RenderPending);
            }
        }
    }

    private void Present(DecodedFrame frame)
    {
        if (_bitmap is null ||
            _bitmap.PixelSize.Width != frame.Width ||
            _bitmap.PixelSize.Height != frame.Height)
        {
            _bitmap = new WriteableBitmap(
                new PixelSize(frame.Width, frame.Height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Opaque);

            VideoImage.Source = _bitmap;
            FitWindow(frame.Width, frame.Height);
        }

        using (ILockedFramebuffer buffer = _bitmap.Lock())
        {
            int rowBytes = frame.Width * 4;

            if (buffer.RowBytes == rowBytes)
            {
                Marshal.Copy(frame.Bgra, 0, buffer.Address, frame.Bgra.Length);
            }
            else
            {
                for (int y = 0; y < frame.Height; y++)
                {
                    Marshal.Copy(
                        frame.Bgra,
                        y * rowBytes,
                        IntPtr.Add(buffer.Address, y * buffer.RowBytes),
                        rowBytes);
                }
            }
        }

        VideoImage.InvalidateVisual();
    }

    private void FitWindow(int width, int height)
    {
        if (_placementRestored)
        {
            return; // user already sized this window for this device
        }

        double chrome = 36;
        double scale = (Height - chrome) / height;
        double targetWidth = Math.Round(width * scale);

        if (targetWidth is > 200 and < 1600 && Math.Abs(targetWidth - Width) > 8)
        {
            Width = targetWidth;
        }
    }

    // ------------------------------------------------------------------ input

    /// <summary>
    /// Converts a point in the Image control into device pixels, undoing the
    /// <c>Stretch="Uniform"</c> letterboxing. Returns false outside the video area.
    /// </summary>
    private bool TryMapPoint(Point point, out int x, out int y)
    {
        x = 0;
        y = 0;

        if (_bitmap is null)
        {
            return false;
        }

        var viewport = VideoViewport.Create(
            VideoImage.Bounds.Width,
            VideoImage.Bounds.Height,
            _bitmap.PixelSize.Width,
            _bitmap.PixelSize.Height);

        return viewport.TryMap(point.X, point.Y, out x, out y);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Control is null)
        {
            return;
        }

        // While locked, injected touches are ignored by the keyguard - but a click can at
        // least wake the screen so the lock panel becomes usable.
        if (_controller.IsLocked)
        {
            _ = _controller.WakeAsync();
            e.Handled = true;
            return;
        }

        PointerPoint point = e.GetCurrentPoint(VideoImage);
        PointerPointProperties props = point.Properties;

        if (props.IsRightButtonPressed)
        {
            SendKey(AndroidKeycode.Back);
            e.Handled = true;
            return;
        }

        if (props.IsMiddleButtonPressed)
        {
            SendKey(AndroidKeycode.Home);
            e.Handled = true;
            return;
        }

        if (!props.IsLeftButtonPressed || !TryMapPoint(point.Position, out int x, out int y))
        {
            return;
        }

        _touchDown = true;
        e.Pointer.Capture(VideoImage);

        Control.InjectTouch(AndroidMotionAction.Down, x, y, _bitmap!.PixelSize.Width, _bitmap.PixelSize.Height,
            actionButton: AndroidButton.Primary, buttons: AndroidButton.Primary);

        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_touchDown || Control is null || _bitmap is null)
        {
            return;
        }

        if (!TryMapPoint(e.GetCurrentPoint(VideoImage).Position, out int x, out int y))
        {
            return;
        }

        Control.InjectTouch(AndroidMotionAction.Move, x, y, _bitmap.PixelSize.Width, _bitmap.PixelSize.Height,
            actionButton: AndroidButton.Primary, buttons: AndroidButton.Primary);

        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_touchDown || Control is null || _bitmap is null)
        {
            return;
        }

        _touchDown = false;
        e.Pointer.Capture(null);

        if (TryMapPoint(e.GetCurrentPoint(VideoImage).Position, out int x, out int y))
        {
            Control.InjectTouch(AndroidMotionAction.Up, x, y, _bitmap.PixelSize.Width, _bitmap.PixelSize.Height,
                pressure: 0, actionButton: AndroidButton.Primary, buttons: AndroidButton.None);
        }

        e.Handled = true;
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (Control is null || _bitmap is null)
        {
            return;
        }

        if (!TryMapPoint(e.GetCurrentPoint(VideoImage).Position, out int x, out int y))
        {
            return;
        }

        short vertical = ToScroll(e.Delta.Y);
        short horizontal = ToScroll(e.Delta.X);

        if (vertical == 0 && horizontal == 0)
        {
            return;
        }

        Control.InjectScroll(x, y, _bitmap.PixelSize.Width, _bitmap.PixelSize.Height, horizontal, vertical);
        e.Handled = true;
    }

    private static short ToScroll(double delta)
    {
        if (delta == 0)
        {
            return 0;
        }

        double units = Math.Clamp(delta, -8, 8);
        return (short)(units * ControlMessageWriter.ScrollUnit);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Control is null)
        {
            return;
        }

        // While the phone is locked the mirror is black (the keyguard is protected), so the
        // window shows its own PIN panel and counts the digits here.
        if (_controller.IsLocked && _controller.HidReady && InputMapper.TryMapToHid(e.Key, out byte lockedUsage))
        {
            if (e.Key == Key.Enter)
            {
                _controller.SendHidKey(0, lockedUsage);
                _pin.Clear();
                UpdatePinDots();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Back)
            {
                if (_pin.Length > 0)
                {
                    _pin.Length--;
                }

                UpdatePinDots();
                _controller.SendHidKey(0, lockedUsage);
                e.Handled = true;
                return;
            }

            if ((e.Key is >= Key.D0 and <= Key.D9) ||
                (e.Key is >= Key.NumPad0 and <= Key.NumPad9) ||
                (e.Key is >= Key.A and <= Key.Z))
            {
                if (_pin.Length < 32)
                {
                    _pin.Append('*');
                    UpdatePinDots();
                }
            }

            _controller.SendHidKey(InputMapper.ToHidModifiers(e.KeyModifiers), lockedUsage);
            e.Handled = true;
            return;
        }

        // Ctrl+V pastes the host clipboard into the device — the only practical way to type
        // non-ASCII text, since INJECT_TEXT only handles characters KeyCharacterMap knows.
        if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _ = PasteToDeviceAsync();
            e.Handled = true;
            return;
        }

        // Ctrl+C asks the device to copy its current selection and pushes the result back.
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _controller.RequestClipboardCopy();
            e.Handled = true;
            return;
        }

        if (InputMapper.TryMap(e.Key, out int keycode))
        {
            if (_controller.HidReady && InputMapper.TryMapToHid(e.Key, out byte usage))
            {
                // The virtual HID keyboard is accepted by the lock screen, which injected
                // keycodes are not.
                _controller.SendHidKey(InputMapper.ToHidModifiers(e.KeyModifiers), usage);
            }
            else
            {
                Control.InjectKeycode(AndroidKeyAction.Down, keycode, 0, InputMapper.ToMetaState(e.KeyModifiers));
            }

            e.Handled = true;
        }
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (Control is null)
        {
            return;
        }

        if (e.Key is Key.V or Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            return;
        }

        if (InputMapper.TryMap(e.Key, out int keycode))
        {
            if (_controller.HidReady)
            {
                _controller.ReleaseHidKeys(InputMapper.ToHidModifiers(e.KeyModifiers));
            }
            else
            {
                Control.InjectKeycode(AndroidKeyAction.Up, keycode, 0, InputMapper.ToMetaState(e.KeyModifiers));
            }

            e.Handled = true;
        }
    }

    private void SendKey(int keycode)
    {
        ControlMessageWriter? control = Control;
        if (control is null)
        {
            return;
        }

        control.InjectKeycode(AndroidKeyAction.Down, keycode);
        control.InjectKeycode(AndroidKeyAction.Up, keycode);
    }

    /// <summary>
    /// Turns the current USB session into a wireless one: adb tcpip, connect, and only then
    /// point the mirror at the network endpoint. If the phone is on another network (a
    /// different SSID is the usual reason) the PC starts its own hotspot and the phone is
    /// moved onto it, so a cross-network phone still ends up wireless.
    /// </summary>
    private async Task SwitchToWirelessAsync()
    {
        string? serial = _controller.CurrentSerial;
        if (string.IsNullOrEmpty(serial))
        {
            ShowStatus("尚未连接设备");
            return;
        }

        if (serial.Contains(':'))
        {
            ShowStatus("当前已经是无线连接");
            return;
        }

        try
        {
            string adbPath = AdbClient.LocateAdb()
                ?? throw new FileNotFoundException("adb.exe not found");
            var adb = new AdbClient(adbPath);

            StatusText.Text = "读取手机 Wi-Fi 地址…";
            string? ip = await adb.GetWifiIpAsync(serial);
            string? phoneSsid = ip is null ? null : await adb.GetWifiSsidAsync(serial);
            bool onHotspot = false;

            if (ip is null || Portglass.Core.NetworkSubnet.FindLocalAddressInSameSubnet(ip) is null)
            {
                AppLog.Warn(
                    $"wireless switch: phone {ip ?? "(no wifi)"} ssid={phoneSsid ?? "(unknown)"} " +
                    "is not on this PC's network; trying the hotspot");

                StatusText.Text = "手机不在同一网络，正在开启电脑热点…";
                HotspotInfo? hotspot = await Hotspot.StartAsync();
                if (hotspot is null)
                {
                    AppLog.Warn("wireless switch: could not start the hotspot");
                    ShowStatus(
                        string.IsNullOrEmpty(phoneSsid)
                            ? "无线失败：手机和电脑不在同一网络"
                            : $"无线失败：手机在「{phoneSsid}」，电脑不在这张网",
                        "无线连接失败：手机和电脑不在同一网络，电脑热点也没能开启。" +
                        "请让手机和电脑连同一个 Wi-Fi，再点 ⇄。");
                    return;
                }

                _hotspotStarted = true;
                AppLog.Info($"hotspot started: ssid={hotspot.Ssid}");

                StatusText.Text = $"让手机加入热点 {hotspot.Ssid} …";
                if (!await adb.JoinWifiAsync(serial, hotspot.Ssid, hotspot.Passphrase))
                {
                    AppLog.Warn("wireless switch: the phone refused the hotspot");
                    ShowStatus(
                        "无线失败：手机没有加入电脑热点",
                        $"无线连接失败：手机（原本在「{phoneSsid ?? "未知网络"}」）没有加入电脑热点 {hotspot.Ssid}。");
                    return;
                }

                string? joined = null;
                for (int attempt = 0; attempt < 20 && joined is null; attempt++)
                {
                    await Task.Delay(1000);
                    string? candidate = await adb.GetWifiIpAsync(serial);
                    if (candidate is not null &&
                        Portglass.Core.NetworkSubnet.FindLocalAddressInSameSubnet(candidate) is not null)
                    {
                        joined = candidate;
                    }
                }

                if (joined is null)
                {
                    AppLog.Warn("wireless switch: the phone never got an address on the hotspot");
                    ShowStatus("无线失败：手机没有拿到热点地址");
                    return;
                }

                ip = joined;
                onHotspot = true;
                AppLog.Info($"phone joined the hotspot at {ip}");
            }

            StatusText.Text = $"开启无线调试 {ip}:5555 …";
            await adb.EnableTcpipAsync(serial, 5555);
            await Task.Delay(1500);

            string endpoint = $"{ip}:5555";
            StatusText.Text = $"连接 {endpoint} …";
            if (!await adb.ConnectAsync(endpoint))
            {
                NetworkDiagnostics.Result diagnosis = await NetworkDiagnostics.ExplainAsync(endpoint);
                AppLog.Warn($"wireless switch failed: {endpoint} — {diagnosis.Advice}");
                ShowStatus(
                    $"无线失败：{endpoint} 不可达",
                    $"无线连接失败：{endpoint} 不可达 — {diagnosis.Advice}");
                return;
            }

            await _controller.SwitchToAsync(endpoint);

            if (onHotspot)
            {
                _hotspotEndpoint = endpoint;
            }

            // Remember it: next launch will try this endpoint before anything else, and the
            // console will re-provision the phone automatically if it comes back over USB.
            var store = new Portglass.Core.Settings.SettingsStore(Portglass.Core.Settings.SettingsStore.DefaultPath);
            var settings = store.Load();
            settings.RememberEndpoint(endpoint);
            settings.RememberWirelessSerial(serial);
            settings.LastSerial = endpoint;
            store.Save(settings);

            ShowStatus(
                onHotspot ? $"已切到无线（电脑热点）{endpoint}" : $"已切换到无线 {endpoint}",
                onHotspot
                    ? $"手机原本在「{phoneSsid ?? "未知网络"}」，已通过电脑热点 {endpoint} 连接。" +
                      "关闭镜像窗口后热点会关掉，手机会自己连回它保存的 Wi-Fi。"
                    : null);
        }
        catch (Exception ex)
        {
            AppLog.Error("wireless switch", ex);
            ShowStatus("无线切换失败", ex.Message);
        }
    }

    /// <summary>
    /// Opens the file picker. Android will not hand a copied file to the clipboard sync, so
    /// pulling a file is the only way a recording gets from the phone to the PC.
    /// </summary>
    private async Task ShowPullFilesAsync()
    {
        string? serial = _controller.CurrentSerial;
        if (string.IsNullOrEmpty(serial))
        {
            ShowStatus("尚未连接设备");
            return;
        }

        try
        {
            string adbPath = AdbClient.LocateAdb()
                ?? throw new FileNotFoundException("adb.exe not found");

            var window = new PullFilesWindow(new AdbClient(adbPath), serial);
            await window.ShowDialog(this);
        }
        catch (Exception ex)
        {
            AppLog.Error("pull: open", ex);
            ShowStatus("取文件失败", ex.Message);
        }
    }

    private async Task PasteToDeviceAsync()
    {
        string? text = await ReadClipboardTextAsync();
        if (!string.IsNullOrEmpty(text))
        {
            _controller.SendClipboard(text);
        }
    }

    private async Task<string?> ReadClipboardTextAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return null;
        }

        try
        {
            // Avalonia 11.3 marks GetTextAsync obsolete in favour of an IAsyncDataTransfer
            // extension that is not available on IClipboard yet; keep the working call.
#pragma warning disable CS0618
            return await clipboard.GetTextAsync();
#pragma warning restore CS0618
        }
        catch
        {
            return null;
        }
    }

    // --------------------------------------------------------------- snapshot

    /// <summary>
    /// Debug hook: set <c>PORTGLASS_SNAPSHOT=&lt;path.png&gt;</c> and the window renders itself to a
    /// PNG a few seconds after the first frame. Rendering the visual tree avoids all the
    /// ambiguity of OS-level screen grabs (DPI, DWM shadows, occlusion).
    /// </summary>
    private void MaybeSnapshot()
    {
        string? path = Environment.GetEnvironmentVariable("PORTGLASS_MIRROR_SNAPSHOT")
            ?? Environment.GetEnvironmentVariable("PORTGLASS_SNAPSHOT");
        if (string.IsNullOrEmpty(path) || Interlocked.Exchange(ref _snapshotTaken, 1) != 0)
        {
            return;
        }

        DispatcherTimer.RunOnce(() =>
        {
            try
            {
                var size = new PixelSize(
                    Math.Max(1, (int)Bounds.Width),
                    Math.Max(1, (int)Bounds.Height));

                using var target = new RenderTargetBitmap(size, new Vector(96, 96));
                target.Render(this);
                target.Save(path);
            }
            catch (Exception ex)
            {
                StatusText.Text = $"snapshot failed: {ex.Message}";
            }
        }, TimeSpan.FromSeconds(2));
    }
}
