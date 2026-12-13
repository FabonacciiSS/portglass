using System.Diagnostics;
using PortholeWin.Adb;
using PortholeWin.Core.Protocol;
using PortholeWin.Media;

namespace PortholeWin.App;

/// <summary>
/// Owns the device session and the decode loop. Frames are pushed to subscribers on a
/// background thread; the UI is responsible for marshalling.
/// </summary>
public sealed class MirrorController : IAsyncDisposable
{
    private readonly object _gate = new();
    private ScrcpySession? _session;
    private FfmpegVideoDecoder? _decoder;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public event Action<DecodedFrame>? FrameDecoded;
    public event Action<MirrorStatus>? StatusChanged;

    public string? DeviceName { get; private set; }
    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>Control channel writer; <c>null</c> until connected with a control socket.</summary>
    public ControlMessageWriter? Control => _session?.Control;

    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }

    public async Task StartAsync(string? serial = null, CancellationToken cancellationToken = default)
    {
        string adbPath = AdbClient.LocateAdb()
            ?? throw new FileNotFoundException("adb.exe not found; run tools/fetch-vendor.ps1");
        string jar = LocateServerJar()
            ?? throw new FileNotFoundException("scrcpy-server.jar not found; run tools/fetch-vendor.ps1");
        string ffmpegRoot = FfmpegRuntime.LocateRoot()
            ?? throw new FileNotFoundException("FFmpeg DLLs not found; run tools/fetch-vendor.ps1");

        var adb = new AdbClient(adbPath);
        var devices = await adb.GetDevicesAsync(cancellationToken).ConfigureAwait(false);

        AdbDevice? device = serial is null
            ? devices.FirstOrDefault(d => d.IsOnline)
            : devices.FirstOrDefault(d => d.Serial == serial);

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

        // Frames have to be read back to the CPU for WriteableBitmap, so software decoding is
        // measurably faster than D3D11VA + av_hwframe_transfer_data. Set PORTHOLE_HW=1 to
        // experiment with the hardware path (it only wins once rendering is zero-copy).
        bool preferHardware = Environment.GetEnvironmentVariable("PORTHOLE_HW") == "1";

        Report(new MirrorStatus($"连接 {device.DisplayName} ...", 0, 0, 0, 0));

        var session = await ScrcpySession.ConnectAsync(
            adb, device.Serial, jar,
            options: new ScrcpyServerOptions(),
            log: message => Report(new MirrorStatus(message, 0, 0, 0, 0)),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!FfmpegVideoDecoder.TryCreate(preferHardware, ffmpegRoot, out var decoder, out string error))
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException($"解码器创建失败：{error}");
        }

        DeviceName = session.DeviceName;

        _session = session;
        _decoder = decoder;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => DecodeLoopAsync(session, decoder!, _cts.Token));

        Report(new MirrorStatus(
            $"已连接 {session.DeviceName} · {session.Codec.ToDisplayName()} · {(decoder!.IsHardware ? "hw" : "sw")}",
            0, 0, 0, 0));    }

    private async Task DecodeLoopAsync(ScrcpySession session, FfmpegVideoDecoder decoder, CancellationToken cancellationToken)
    {
        var framer = new VideoStreamFramer(session.VideoStream);
        byte[]? pendingConfig = null;

        int width = 0, height = 0;
        int frames = 0;
        var windowStart = Stopwatch.StartNew();
        var windowFrames = 0;
        var windowPackets = 0;
        double windowMs = 0;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                VideoHeader? header = await framer.TryReadHeaderAsync(cancellationToken).ConfigureAwait(false);
                if (header is null)
                {
                    Report(new MirrorStatus("视频流结束（设备可能已断开）", width, height, 0, 0));
                    break;
                }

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
                    Report(new MirrorStatus(
                        $"{width}×{height} · {fps:F0}fps · {avgMs:F1}ms · {frames}帧",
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
            Report(new MirrorStatus($"解码中断：{ex.Message}", width, height, 0, 0));
        }
    }

    private void Report(MirrorStatus status) => StatusChanged?.Invoke(status);

    private static string? LocateServerJar()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "vendor", "scrcpy-server.jar");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;
        ScrcpySession? session;
        FfmpegVideoDecoder? decoder;

        lock (_gate)
        {
            cts = _cts;
            loop = _loop;
            session = _session;
            decoder = _decoder;
            _cts = null;
            _loop = null;
            _session = null;
            _decoder = null;
        }

        cts?.Cancel();

        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch
            {
                // already reported
            }
        }

        if (session is not null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        decoder?.Dispose();
        cts?.Dispose();
    }
}

public readonly record struct MirrorStatus(string Message, int Width, int Height, double Fps, double DecodeMs);
