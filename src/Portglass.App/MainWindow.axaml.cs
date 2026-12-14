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
        Dispatcher.UIThread.Post(() => StatusText.Text = status.Message);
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
    /// point the mirror at the network endpoint. If the connect fails (client-isolated Wi-Fi
    /// is the usual reason) nothing is switched, so the USB session keeps working.
    /// </summary>
    private async Task SwitchToWirelessAsync()
    {
        string? serial = _controller.CurrentSerial;
        if (string.IsNullOrEmpty(serial))
        {
            StatusText.Text = "尚未连接设备";
            return;
        }

        if (serial.Contains(':'))
        {
            StatusText.Text = "当前已经是无线连接";
            return;
        }

        try
        {
            string adbPath = AdbClient.LocateAdb()
                ?? throw new FileNotFoundException("adb.exe not found");
            var adb = new AdbClient(adbPath);

            StatusText.Text = "读取手机 Wi-Fi 地址…";
            string? ip = await adb.GetWifiIpAsync(serial);
            if (ip is null)
            {
                StatusText.Text = "手机没有连接 Wi-Fi，无法切换";
                return;
            }

            StatusText.Text = $"开启无线调试 {ip}:5555 …";
            await adb.EnableTcpipAsync(serial, 5555);
            await Task.Delay(1500);

            string endpoint = $"{ip}:5555";
            StatusText.Text = $"连接 {endpoint} …";
            if (!await adb.ConnectAsync(endpoint))
            {
                // A timeout means two very different things: the phone is on another network,
                // or the router isolates clients. The first one is common and cheap to detect.
                if (Portglass.Core.NetworkSubnet.FindLocalAddressInSameSubnet(ip) is null)
                {
                    AppLog.Warn($"wireless switch failed: phone {ip} is on a different network");
                    StatusText.Text =
                        $"无线连接失败：手机在 {ip}，电脑不在同一网段。请把手机连到电脑所在的 Wi-Fi，或让电脑加入手机所在的网络。";
                    return;
                }

                NetworkDiagnostics.Result diagnosis = await NetworkDiagnostics.ExplainAsync(endpoint);
                AppLog.Warn($"wireless switch failed: {endpoint} — {diagnosis.Advice}");
                StatusText.Text = $"无线连接失败：{endpoint} 不可达 — {diagnosis.Advice}";
                return;
            }

            await _controller.SwitchToAsync(endpoint);

            // Remember it: next launch will try this endpoint before anything else, and the
            // console will re-provision the phone automatically if it comes back over USB.
            var store = new Portglass.Core.Settings.SettingsStore(Portglass.Core.Settings.SettingsStore.DefaultPath);
            var settings = store.Load();
            settings.RememberEndpoint(endpoint);
            settings.RememberWirelessSerial(serial);
            settings.LastSerial = endpoint;
            store.Save(settings);

            StatusText.Text = $"已切换到无线 {endpoint}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"无线切换失败：{ex.Message}";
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
