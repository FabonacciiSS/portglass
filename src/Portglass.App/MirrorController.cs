using System.Diagnostics;
using Portglass.Adb;
using Portglass.Core.Protocol;
using Portglass.Media;

namespace Portglass.App;

/// <summary>
/// Owns the device session, the decode loop and the reconnect policy. Frames and status
/// updates are raised on a background thread; the UI marshals them.
/// </summary>
public sealed class MirrorController : IAsyncDisposable
{
    private const int FirstFrameTimeoutSeconds = 10;
    private const int MaxReconnectDelaySeconds = 10;

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _supervisor;
    private volatile ScrcpySession? _session;
    private volatile string? _serial;
    private volatile bool _locked;
    private volatile bool _hidReady;
    private CancellationTokenSource? _lockCts;
    private AdbClient? _adb;
    private string? _deviceSerial;
    private DateTime _lastLockCheck = DateTime.MinValue;
    private FfmpegVideoDecoder? _decoder;
    private long _clipboardSequence;
    private string? _lastPushedClipboard;

    public event Action<DecodedFrame>? FrameDecoded;
    public event Action<MirrorStatus>? StatusChanged;
    public event Action<string>? RemoteClipboardReceived;

    /// <summary>Raised when the keyguard state flips, so the UI can show the unlock panel.</summary>
    public event Action<bool>? LockChanged;

    public bool IsLocked => _locked;

    public string? DeviceName { get; private set; }
    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }

    /// <summary>The adb serial currently in use (a USB serial or <c>host:port</c>).</summary>
    public string? CurrentSerial => _serial;

    /// <summary>Control channel writer; <c>null</c> while disconnected.</summary>
    public ControlMessageWriter? Control => _session?.Control;

    public Task StartAsync(string? serial = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_supervisor is { IsCompleted: false })
            {
                return Task.CompletedTask;
            }

            _serial = serial;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _supervisor = Task.Run(() => SuperviseAsync(_cts.Token));
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Tears the current supervisor down and starts a new one against another serial, used
    /// when switching from USB to a wireless endpoint.
    /// </summary>
    public async Task SwitchToAsync(string serial, CancellationToken cancellationToken = default)
    {
        await StopSupervisorAsync().ConfigureAwait(false);
        await StartAsync(serial, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Connect → decode → on any failure, rebuild the whole session. A scrcpy session cannot
    /// be resumed: reverse rule, server process and both sockets all have to be recreated.
    /// </summary>
    private async Task SuperviseAsync(CancellationToken cancellationToken)
    {
        int attempt = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                Report(attempt == 0
                    ? new MirrorStatus("正在连接设备…", 0, 0, 0, 0)
                    : new MirrorStatus($"正在重连（第 {attempt} 次）…", VideoWidth, VideoHeight, 0, 0));

                await ConnectAsync(_serial, cancellationToken).ConfigureAwait(false);
                attempt = 0;

                await DecodeLoopAsync(cancellationToken).ConfigureAwait(false);
                Report(new MirrorStatus("连接已断开，准备重连…", VideoWidth, VideoHeight, 0, 0));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLog.Error("supervisor", ex);
                Report(new MirrorStatus($"连接失败：{ex.Message}", VideoWidth, VideoHeight, 0, 0));
            }
            finally
            {
                await TeardownAsync().ConfigureAwait(false);
            }

            int delaySeconds = Math.Min(MaxReconnectDelaySeconds, 1 << Math.Min(attempt, 4)); // 1,2,4,8,10
            attempt++;

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ConnectAsync(string? serial, CancellationToken cancellationToken)
    {
        string adbPath = AdbClient.LocateAdb()
            ?? throw new FileNotFoundException("adb.exe not found; run tools/fetch-vendor.ps1");
        string jar = LocateServerJar()
            ?? throw new FileNotFoundException("scrcpy-server.jar not found; run tools/fetch-vendor.ps1");
        string ffmpegRoot = FfmpegRuntime.LocateRoot()
            ?? throw new FileNotFoundException("FFmpeg DLLs not found; run tools/fetch-vendor.ps1");

        var adb = new AdbClient(adbPath);
        var devices = await adb.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
        AppLog.Info($"connect: serial={serial ?? "(auto)"} devices=[{string.Join(", ", devices.Select(d => $"{d.Serial}:{d.State}"))}]");

        AdbDevice? device = serial is null
            ? devices.FirstOrDefault(d => d.IsOnline)
            : devices.FirstOrDefault(d => d.Serial == serial);

        // A network transport that is listed but offline - typical right after the USB cable
        // is pulled - never recovers by itself: adb keeps the stale entry and every command
        // fails with "device offline". Drop it and connect again.
        bool networkSerial = serial?.Contains(':') == true;
        if (networkSerial && (device is null || !device.IsOnline))
        {
            Report(new MirrorStatus($"无线连接中断，正在重连 {serial} …", VideoWidth, VideoHeight, 0, 0));
            AppLog.Info($"stale network transport {serial} (state={device?.State ?? "missing"}), reconnecting");

            try
            {
                await adb.DisconnectAsync(serial!, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"disconnect failed: {ex.Message}");
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            await adb.ConnectAsync(serial!, cancellationToken).ConfigureAwait(false);

            devices = await adb.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
            device = devices.FirstOrDefault(d => d.Serial == serial);
            AppLog.Info($"after reconnect: state={device?.State ?? "missing"}");
        }

        if (device is null)
        {
            throw new AdbException(devices.Count == 0
                ? "没有找到设备。请确认已开启 USB 调试并在手机上授权本机。"
                : $"设备 {serial} 不在线");
        }

        if (!device.IsOnline)
        {
            throw new AdbException($"设备状态为 {device.State}，需要为 device（在手机上点「允许 USB 调试」）");
        }

        // Frames are read back to the CPU for WriteableBitmap, so software decoding is
        // measurably faster than D3D11VA + av_hwframe_transfer_data. PORTGLASS_HW=1 opts into
        // the hardware path for experiments.
        bool preferHardware = Environment.GetEnvironmentVariable("PORTGLASS_HW") == "1";

        var session = await ScrcpySession.ConnectAsync(
            adb, device.Serial, jar,
            options: new ScrcpyServerOptions(),
            log: message => Report(new MirrorStatus(message, VideoWidth, VideoHeight, 0, 0)),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!FfmpegVideoDecoder.TryCreate(preferHardware, ffmpegRoot, out var decoder, out string error))
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException($"解码器创建失败：{error}");
        }

        session.DeviceMessageReceived += OnDeviceMessage;

        DeviceName = session.DeviceName;
        _session = session;
        _decoder = decoder;
        _adb = adb;
        _deviceSerial = device.Serial;

        // Turn the screen on and find out whether a secure keyguard is in the way. Android
        // refuses injected input on a secure lock screen, so the best we can do is say so.
        try
        {
            await adb.WakeUpAsync(device.Serial, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // wake-up is best effort
        }

        _locked = await adb.IsLockedAsync(device.Serial, cancellationToken).ConfigureAwait(false);
        AppLog.Info($"connected {device.Serial}: locked={_locked}");
        LockChanged?.Invoke(_locked);

        CreateHidKeyboard();

        string lockNote = _locked ? " · 已锁屏（请在手机上解锁）" : string.Empty;

        Report(new MirrorStatus(
            $"已连接 {session.DeviceName} · {session.Codec.ToDisplayName()} · {(decoder!.IsHardware ? "hw" : "sw")}{lockNote}",
            VideoWidth, VideoHeight, 0, 0));
    }

    private void OnDeviceMessage(DeviceMessage message)
    {
        if (message is not ClipboardMessage clipboard)
        {
            return;
        }

        // Ignore the echo of what we just pushed, otherwise a paste ping-pongs forever.
        if (string.Equals(clipboard.Text, _lastPushedClipboard, StringComparison.Ordinal))
        {
            return;
        }

        RemoteClipboardReceived?.Invoke(clipboard.Text);
    }

    private void CreateHidKeyboard()
    {
        ControlMessageWriter? control = Control;
        if (control is null)
        {
            return;
        }

        try
        {
            control.UhidCreate(
                HidKeyboard.DefaultId,
                HidKeyboard.VendorId,
                HidKeyboard.ProductId,
                HidKeyboard.DeviceName,
                HidKeyboard.ReportDescriptor);

            _hidReady = true;
            AppLog.Info("uhid keyboard created");
        }
        catch (Exception ex)
        {
            _hidReady = false;
            AppLog.Warn($"uhid keyboard unavailable: {ex.Message}");
        }
    }

    /// <summary>True when the virtual HID keyboard is registered and can type into the lock screen.</summary>
    public bool HidReady => _hidReady;

    public void SendHidKey(byte modifiers, byte usage)
    {
        ControlMessageWriter? control = Control;
        if (control is null || !_hidReady)
        {
            return;
        }

        Span<byte> report = stackalloc byte[HidKeyboard.ReportSize];
        HidKeyboard.WriteReport(report, modifiers, usage);
        control.UhidInput(HidKeyboard.DefaultId, report);
    }

    /// <summary>Releases every key (all-zero report), used on key up and on focus loss.</summary>
    public void ReleaseHidKeys(byte modifiers = 0)
    {
        ControlMessageWriter? control = Control;
        if (control is null || !_hidReady)
        {
            return;
        }

        Span<byte> report = stackalloc byte[HidKeyboard.ReportSize];
        HidKeyboard.WriteReport(report, modifiers, HidKeyboard.Usage.None);
        control.UhidInput(HidKeyboard.DefaultId, report);
    }

    /// <summary>Pushes the host clipboard to the device (Ctrl+V).</summary>
    public void SendClipboard(string text, bool paste = true)
    {
        ControlMessageWriter? control = Control;
        if (control is null || string.IsNullOrEmpty(text))
        {
            return;
        }

        _lastPushedClipboard = text;
        control.SetClipboard(Interlocked.Increment(ref _clipboardSequence), text, paste);
    }

    /// <summary>Asks the device to copy the current selection and send its clipboard back.</summary>
    public void RequestClipboardCopy()
    {
        Control?.GetClipboard(1); // COPY_KEY_COPY
    }

    private async Task DecodeLoopAsync(CancellationToken cancellationToken)
    {
        ScrcpySession session = _session ?? throw new InvalidOperationException("no session");
        FfmpegVideoDecoder decoder = _decoder ?? throw new InvalidOperationException("no decoder");

        var framer = new VideoStreamFramer(session.VideoStream);
        byte[]? pendingConfig = null;
        bool receivedAnything = false;

        int width = VideoWidth, height = VideoHeight;
        int frames = 0;
        var windowStart = Stopwatch.StartNew();
        var windowFrames = 0;
        var windowPackets = 0;
        double windowMs = 0;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                VideoHeader? header = receivedAnything
                    ? await framer.TryReadHeaderAsync(cancellationToken).ConfigureAwait(false)
                    : await ReadFirstPacketAsync(framer, cancellationToken).ConfigureAwait(false);

                if (header is null)
                {
                    return; // stream closed: the supervisor will reconnect
                }

                receivedAnything = true;
                var h = header.Value;

                if (h.Kind == VideoPacketKind.Session)
                {
                    width = h.Width;
                    height = h.Height;
                    VideoWidth = width;
                    VideoHeight = height;
                    Report(new MirrorStatus($"分辨率 {width}×{height}", width, height, 0, 0));
                    continue;
                }

                byte[] payload = await framer.ReadPayloadAsync(h, cancellationToken).ConfigureAwait(false);

                if (h.Kind == VideoPacketKind.Config)
                {
                    pendingConfig = payload;
                    continue;
                }

                if (pendingConfig is not null)
                {
                    var combined = new byte[pendingConfig.Length + payload.Length];
                    Buffer.BlockCopy(pendingConfig, 0, combined, 0, pendingConfig.Length);
                    Buffer.BlockCopy(payload, 0, combined, pendingConfig.Length, payload.Length);
                    payload = combined;
                    pendingConfig = null;
                }

                var sw = Stopwatch.StartNew();
                var produced = decoder.Decode(payload, h.Pts);
                sw.Stop();
                windowMs += sw.Elapsed.TotalMilliseconds;
                windowPackets++;

                foreach (var frame in produced)
                {
                    frames++;
                    windowFrames++;
                    FrameDecoded?.Invoke(frame);
                }

                if (windowStart.ElapsedMilliseconds >= 1000)
                {
                    double seconds = windowStart.Elapsed.TotalSeconds;
                    double fps = windowFrames / seconds;
                    double avgMs = windowPackets > 0 ? windowMs / windowPackets : 0;

                    // Re-check the keyguard now and then so the hint disappears once the user
                    // unlocks the phone, without running dumpsys every second.
                    if (_locked && DateTime.UtcNow - _lastLockCheck > TimeSpan.FromSeconds(3))
                    {
                        _lastLockCheck = DateTime.UtcNow;
                        AdbClient? adbForLock = _adb;
                        string? serialForLock = _deviceSerial;
                        if (adbForLock is not null && serialForLock is not null)
                        {
                            bool wasLocked = _locked;
                            _locked = await adbForLock.IsLockedAsync(serialForLock, cancellationToken)
                                .ConfigureAwait(false);

                            if (wasLocked != _locked)
                            {
                                AppLog.Info($"lock state changed: {_locked}");
                                LockChanged?.Invoke(_locked);

                                if (!_locked)
                                {
                                    // The keyguard surface is black and the encoder may have
                                    // gone idle behind it; ask for a fresh keyframe so the
                                    // mirror shows the unlocked screen immediately.
                                    try
                                    {
                                        Control?.ResetVideo();
                                    }
                                    catch (Exception ex)
                                    {
                                        AppLog.Warn($"reset video failed: {ex.Message}");
                                    }
                                }
                            }
                        }
                    }

                    string lockNote = _locked ? " · 已锁屏（请在手机上解锁）" : string.Empty;

                    Report(new MirrorStatus(
                        $"{width}×{height} · {fps:F0}fps · {avgMs:F1}ms · {frames}帧{lockNote}",
                        width, height, fps, avgMs));

                    windowStart.Restart();
                    windowFrames = 0;
                    windowPackets = 0;
                    windowMs = 0;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            AppLog.Error("decode", ex);
            Report(new MirrorStatus($"解码中断：{ex.Message}", width, height, 0, 0));
        }
    }

    /// <summary>
    /// The first read gets a deadline: a session that connects but never sends a frame would
    /// otherwise sit on a black window forever.
    /// </summary>
    private static async Task<VideoHeader?> ReadFirstPacketAsync(
        VideoStreamFramer framer,
        CancellationToken cancellationToken)
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(FirstFrameTimeoutSeconds));

        try
        {
            return await framer.TryReadHeaderAsync(watchdog.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"首帧超时（{FirstFrameTimeoutSeconds} 秒内没有收到视频数据）");
        }
    }

    private async Task StopSupervisorAsync()
    {
        CancellationTokenSource? cts;
        Task? supervisor;

        lock (_gate)
        {
            cts = _cts;
            supervisor = _supervisor;
            _cts = null;
            _supervisor = null;
        }

        cts?.Cancel();

        if (supervisor is not null)
        {
            try
            {
                await supervisor.ConfigureAwait(false);
            }
            catch
            {
                // already reported by the loop
            }
        }

        cts?.Dispose();
        await TeardownAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Polls the keyguard independently of the video stream: while the phone is locked the
    /// mirror receives no frames at all (the keyguard is protected), so a check driven by
    /// incoming frames would never notice the unlock.
    /// </summary>
    private void StartLockWatcher(AdbClient adb, string serial, CancellationToken cancellationToken)
    {
        _lockCts?.Dispose();
        _lockCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        CancellationToken token = _lockCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_locked ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(10), token)
                        .ConfigureAwait(false);

                    bool locked = await adb.IsLockedAsync(serial, token).ConfigureAwait(false);
                    if (locked == _locked)
                    {
                        continue;
                    }

                    _locked = locked;
                    AppLog.Info($"lock state changed: {locked}");
                    LockChanged?.Invoke(locked);

                    if (!locked)
                    {
                        Control?.ResetVideo();
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"lock watcher: {ex.Message}");
                }
            }
        }, token);
    }

    private async Task TeardownAsync()
    {
        if (_hidReady)
        {
            try
            {
                Control?.UhidDestroy(HidKeyboard.DefaultId);
            }
            catch
            {
                // best effort
            }

            _hidReady = false;
        }

        ScrcpySession? session = _session;
        _session = null;

        FfmpegVideoDecoder? decoder = _decoder;
        _decoder = null;

        if (session is not null)
        {
            session.DeviceMessageReceived -= OnDeviceMessage;
            await session.DisposeAsync().ConfigureAwait(false);
        }

        decoder?.Dispose();
    }

    private void Report(MirrorStatus status) => StatusChanged?.Invoke(status);

    private static string? LocateServerJar()
    {
        return Portglass.Core.RuntimeAssets.Find("scrcpy-server.jar");
    }

    public async ValueTask DisposeAsync()
    {
        await StopSupervisorAsync().ConfigureAwait(false);
    }
}

public readonly record struct MirrorStatus(string Message, int Width, int Height, double Fps, double DecodeMs);
