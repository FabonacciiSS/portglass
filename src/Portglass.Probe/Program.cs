using System.Diagnostics;
using System.Text;
using Portglass.Adb;
using Portglass.Core.Protocol;
using Portglass.Media;

Console.OutputEncoding = Encoding.UTF8;

string? input = null;
string outDir = Path.Combine("build", "probe");
int maxFrames = 3;
int seconds = 8;
bool software = false;
bool live = false;
string? ffmpegRoot = null;
string? serial = null;
string? adbPath = null;
string? serverJar = null;
string? sendKey = null;
string? tap = null;
string? clipboardTest = null;
string? hidTypes = null;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--input": input = args[++i]; break;
        case "--out": outDir = args[++i]; break;
        case "--frames": maxFrames = int.Parse(args[++i]); break;
        case "--seconds": seconds = int.Parse(args[++i]); break;
        case "--software": software = true; break;
        case "--live": live = true; break;
        case "--ffmpeg": ffmpegRoot = args[++i]; break;
        case "--serial": serial = args[++i]; break;
        case "--adb": adbPath = args[++i]; break;
        case "--server": serverJar = args[++i]; break;
        case "--send-key": sendKey = args[++i]; break;
        case "--tap": tap = args[++i]; break;
        case "--clipboard-test": clipboardTest = args[++i]; break;
        case "--hid-types": hidTypes = args[++i]; break;
        case "-h" or "--help":
            PrintHelp();
            return 0;
        default:
            Console.Error.WriteLine($"unknown argument: {args[i]}");
            PrintHelp();
            return 2;
    }
}

string? root = ResolveFfmpegRoot(ffmpegRoot);
if (root is null)
{
    Console.Error.WriteLine("ffmpeg DLLs not found. Put avcodec-*.dll etc. in vendor/ffmpeg/bin or pass --ffmpeg <dir>");
    return 3;
}

if (!FfmpegVideoDecoder.TryCreate(!software, root, out var decoder, out string decodeError))
{
    Console.Error.WriteLine($"decoder creation failed: {decodeError}");
    return 4;
}

Directory.CreateDirectory(outDir);

using (decoder)
{
    Console.WriteLine($"ffmpeg   {root}");
    Console.WriteLine($"decoder  {decoder!.CodecName}  hw={(decoder.IsHardware ? "d3d11va" : "software")}");
    Console.WriteLine();

    var stats = new FrameStats();

    if (live)
    {
        return await RunLiveAsync(decoder, stats, outDir, maxFrames, seconds, serial, adbPath, serverJar, sendKey, tap, clipboardTest, hidTypes);
    }

    if (input is null)
    {
        PrintHelp();
        return 2;
    }

    if (!File.Exists(input))
    {
        Console.Error.WriteLine($"input not found: {input}");
        return 2;
    }

    using var stream = File.OpenRead(input);
    await RunStreamAsync(stream, decoder, stats, outDir, maxFrames, CancellationToken.None, control: null, tap: null);
    stats.Print();
    PrintViewHint(outDir, stats, maxFrames);
}

return 0;

static async Task<int> RunLiveAsync(
    FfmpegVideoDecoder decoder,
    FrameStats stats,
    string outDir,
    int maxFrames,
    int seconds,
    string? serial,
    string? adbPath,
    string? serverJar,
    string? sendKey,
    string? tap,
    string? clipboardTest,
    string? hidTypes)
{    string adb = ResolveAdb(adbPath);
    string jar = ResolveServerJar(serverJar);
    Console.WriteLine($"adb      {adb}");
    Console.WriteLine($"server   {jar}");

    var client = new AdbClient(adb);
    var devices = await client.GetDevicesAsync();
    if (devices.Count == 0)
    {
        Console.Error.WriteLine("no devices. Enable USB debugging and authorize this computer.");
        return 5;
    }

    AdbDevice device = serial is null
        ? devices.FirstOrDefault(d => d.IsOnline) ?? devices[0]
        : devices.FirstOrDefault(d => d.Serial == serial) ?? devices[0];

    Console.WriteLine($"device   {device.Serial}  {device.DisplayName}  [{device.State}]");
    if (!device.IsOnline)
    {
        Console.Error.WriteLine($"device state is '{device.State}', expected 'device'");
        return 5;
    }

    await using var session = await ScrcpySession.ConnectAsync(
        client, device.Serial, jar,
        options: new ScrcpyServerOptions(),
        log: message => Console.WriteLine($"         {message}"));

    Console.WriteLine($"live     {session.DeviceName}  {session.Codec.ToDisplayName()}");
    Console.WriteLine();

    if (!string.IsNullOrEmpty(sendKey))
    {
        if (!AndroidKeycode.TryParse(sendKey, out int keycode))
        {
            Console.Error.WriteLine($"unknown key name: {sendKey}");
            return 7;
        }

        if (session.Control is null)
        {
            Console.Error.WriteLine("no control socket; cannot send keys");
            return 7;
        }

        session.Control.InjectKeycode(AndroidKeyAction.Down, keycode);
        session.Control.InjectKeycode(AndroidKeyAction.Up, keycode);
        Console.WriteLine($"sent     {sendKey} (keycode {keycode})");
        await Task.Delay(400);
    }

    (int X, int Y)? tapPoint = null;    if (!string.IsNullOrEmpty(tap))
    {
        string[] parts = tap.Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0], out int tx) || !int.TryParse(parts[1], out int ty))
        {
            Console.Error.WriteLine("--tap expects x,y");
            return 7;
        }

        tapPoint = (tx, ty);
    }

    if (!string.IsNullOrEmpty(hidTypes))
    {
        if (session.Control is null)
        {
            Console.Error.WriteLine("no control socket; cannot test HID");
            return 7;
        }

        session.Control.UhidCreate(
            HidKeyboard.DefaultId,
            HidKeyboard.VendorId,
            HidKeyboard.ProductId,
            HidKeyboard.DeviceName,
            HidKeyboard.ReportDescriptor);

        Console.WriteLine($"HID typing: {hidTypes}");
        await Task.Delay(500);

        foreach (char c in hidTypes)
        {
            byte usage = char.IsAsciiDigit(c)
                ? HidKeyboard.Usage.Digit(c - '0')
                : c == '\n' ? HidKeyboard.Usage.Enter : HidKeyboard.Usage.Letter(c);

            if (usage == HidKeyboard.Usage.None)
            {
                continue;
            }

            var report = new byte[HidKeyboard.ReportSize];
            HidKeyboard.WriteReport(report, 0, usage);
            session.Control.UhidInput(HidKeyboard.DefaultId, report);

            HidKeyboard.WriteReport(report, 0, 0);
            session.Control.UhidInput(HidKeyboard.DefaultId, report);

            await Task.Delay(150);
        }

        await Task.Delay(300);
        session.Control.UhidDestroy(HidKeyboard.DefaultId);
        Console.WriteLine("RESULT=HID_SENT");
        return 0;
    }

    if (!string.IsNullOrEmpty(clipboardTest))    {
        if (session.Control is null)
        {
            Console.Error.WriteLine("没有控制通道，无法测试剪贴板");
            return 7;
        }

        var received = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        void Handler(DeviceMessage message)
        {
            if (message is ClipboardMessage clip)
            {
                received.TrySetResult(clip.Text);
            }
        }

        session.DeviceMessageReceived += Handler;
        try
        {
            Console.WriteLine($"clipboard set -> {clipboardTest}");
            session.Control.SetClipboard(1, clipboardTest, paste: false);
            await Task.Delay(500);
            session.Control.GetClipboard(0);

            Task completed = await Task.WhenAny(received.Task, Task.Delay(5000));
            if (completed != received.Task)
            {
                Console.Error.WriteLine("剪贴板回环失败：设备没有回复");
                return 8;
            }

            string? got = await received.Task;
            Console.WriteLine($"clipboard got <- {got}");
            bool match = string.Equals(got, clipboardTest, StringComparison.Ordinal);
            Console.WriteLine(match ? "剪贴板回环 OK" : "剪贴板回环内容不一致");
            Console.WriteLine(match ? "RESULT=CLIPBOARD_OK" : "RESULT=CLIPBOARD_MISMATCH");
            if (!match)
            {
                return 8;
            }
        }
        finally
        {
            session.DeviceMessageReceived -= Handler;
        }
    }

    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
    try
    {
        await RunStreamAsync(session.VideoStream, decoder, stats, outDir, maxFrames, cts.Token, session.Control, tapPoint);
    }
    catch (OperationCanceledException)
    {
        // expected: we asked for a fixed capture window
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"stream error: {ex.Message}");
        Console.Error.WriteLine("--- server output ---");
        Console.Error.WriteLine(session.ServerLog.TrimEnd());
        return 6;
    }

    stats.Print();
    PrintViewHint(outDir, stats, maxFrames);
    return 0;
}

static async Task RunStreamAsync(
    Stream stream,
    FfmpegVideoDecoder decoder,
    FrameStats stats,
    string outDir,
    int maxFrames,
    CancellationToken cancellationToken,
    ControlMessageWriter? control,
    (int X, int Y)? tap)
{
    var framer = new VideoStreamFramer(stream);
    byte[]? pendingConfig = null;
    bool tapSent = false;

    while (true)
    {
        VideoHeader? header = await framer.TryReadHeaderAsync(cancellationToken);
        if (header is null)
        {
            return;
        }

        var h = header.Value;
        if (h.Kind == VideoPacketKind.Session)
        {
            stats.Width = h.Width;
            stats.Height = h.Height;
            Console.WriteLine($"session  {h.Width}x{h.Height}");

            if (!tapSent && tap is { } point && control is not null)
            {
                control.InjectTouch(AndroidMotionAction.Down, point.X, point.Y, h.Width, h.Height,
                    actionButton: AndroidButton.Primary, buttons: AndroidButton.Primary);
                control.InjectTouch(AndroidMotionAction.Up, point.X, point.Y, h.Width, h.Height,
                    pressure: 0, actionButton: AndroidButton.Primary, buttons: AndroidButton.None);
                tapSent = true;
                Console.WriteLine($"tap      {point.X},{point.Y} on {h.Width}x{h.Height}");
            }

            continue;
        }

        byte[] payload = await framer.ReadPayloadAsync(h, cancellationToken);

        if (h.Kind == VideoPacketKind.Config)
        {
            stats.Configs++;
            pendingConfig = payload;
            continue;
        }

        if (pendingConfig != null)
        {
            var combined = new byte[pendingConfig.Length + payload.Length];
            Buffer.BlockCopy(pendingConfig, 0, combined, 0, pendingConfig.Length);
            Buffer.BlockCopy(payload, 0, combined, pendingConfig.Length, payload.Length);
            payload = combined;
            pendingConfig = null;
        }

        stats.Packets++;
        var sw = Stopwatch.StartNew();
        var produced = decoder.Decode(payload, h.Pts);
        sw.Stop();
        stats.AddDecodeTime(sw.ElapsedTicks);

        foreach (var frame in produced)
        {
            stats.AddFrame(frame, outDir, maxFrames);
            if (stats.Frames <= maxFrames)
            {
                Console.WriteLine($"frame    #{stats.Frames - 1} {frame.Width}x{frame.Height} pts={frame.PtsMicroseconds}");
            }
        }
    }
}

static void PrintViewHint(string outDir, FrameStats stats, int maxFrames)
{
    if (stats.Frames == 0 || maxFrames == 0 || stats.Width == 0)
    {
        return;
    }

    Console.WriteLine();
    Console.WriteLine("to view the saved frames:");
    Console.WriteLine($"  ffmpeg -f rawvideo -pix_fmt bgra -s {stats.Width}x{stats.Height} -i {Path.Combine(outDir, "frame_000.bgra")} {Path.Combine(outDir, "frame_000.png")}");
}

static string ResolveAdb(string? explicitPath)
{
    if (!string.IsNullOrWhiteSpace(explicitPath))
    {
        return Path.GetFullPath(explicitPath);
    }

    return AdbClient.LocateAdb()
        ?? throw new FileNotFoundException("adb.exe not found; pass --adb <path> or run tools/fetch-vendor.ps1");
}

static string ResolveServerJar(string? explicitPath)
{
    if (!string.IsNullOrWhiteSpace(explicitPath))
    {
        return Path.GetFullPath(explicitPath);
    }

    return Portglass.Core.RuntimeAssets.Find("scrcpy-server.jar")
        ?? throw new FileNotFoundException("scrcpy-server.jar not found; run tools/fetch-vendor.ps1");
}

static string? ResolveFfmpegRoot(string? explicitPath)
{
    if (!string.IsNullOrWhiteSpace(explicitPath))
    {
        return Directory.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;
    }

    string? env = Environment.GetEnvironmentVariable("PORTGLASS_FFMPEG");
    if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
    {
        return Path.GetFullPath(env);
    }

    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null)
    {
        string candidate = Path.Combine(dir.FullName, "vendor", "ffmpeg", "bin");
        if (Directory.Exists(candidate))
        {
            return candidate;
        }

        dir = dir.Parent;
    }

    return null;
}

static void PrintHelp()
{
    Console.WriteLine("""
        Portglass.Probe — decode scrcpy video, from a file or live from a device

        file mode:
          --input <raw.bin>   capture from: python tools/spike.py --capture-raw

        live mode:
          --live              connect to the device and stream
          --seconds <n>       capture window (default 8)
          --serial <id>       adb serial (default: first online device)
          --adb <path>        adb.exe (default: vendor/adb.exe)
          --server <path>     scrcpy-server.jar (default: vendor/scrcpy-server.jar)
          --send-key <name>   send one key after connecting, e.g. back, home, app_switch

        both:
          --out <dir>         where to write BGRA frames (default build/probe)
          --frames <n>        how many frames to save (default 3)
          --software          force software decoding
          --ffmpeg <dir>      directory with avcodec-*.dll (default vendor/ffmpeg/bin)
        """);
}

internal sealed class FrameStats
{
    private long _decodeTicks;
    private int _decodeSamples;

    public int Width { get; set; }
    public int Height { get; set; }
    public int Packets { get; set; }
    public int Configs { get; set; }
    public int Frames { get; private set; }
    public long FirstPts { get; private set; } = -1;
    public long LastPts { get; private set; } = -1;

    public void AddDecodeTime(long ticks)
    {
        _decodeTicks += ticks;
        _decodeSamples++;
    }

    public void AddFrame(DecodedFrame frame, string outDir, int maxFrames)
    {
        int index = Frames;
        Frames++;

        if (FirstPts < 0)
        {
            FirstPts = frame.PtsMicroseconds;
        }

        LastPts = frame.PtsMicroseconds;

        if (index < maxFrames)
        {
            string path = Path.Combine(outDir, $"frame_{index:000}.bgra");
            File.WriteAllBytes(path, frame.Bgra);
            File.WriteAllText(Path.Combine(outDir, $"frame_{index:000}.txt"), $"{frame.Width}x{frame.Height}\n");
        }
    }

    public void Print()
    {
        Console.WriteLine();
        Console.WriteLine($"packets  {Packets} (config {Configs})");
        Console.WriteLine($"frames   {Frames}");

        if (Frames > 1 && LastPts > FirstPts)
        {
            double seconds = (LastPts - FirstPts) / 1_000_000.0;
            Console.WriteLine($"span     {seconds:F2}s  ~{Frames / seconds:F1} fps");
        }

        if (_decodeSamples > 0)
        {
            double avgMs = _decodeTicks * 1000.0 / Stopwatch.Frequency / _decodeSamples;
            Console.WriteLine($"decode   {avgMs:F2} ms/packet avg ({_decodeSamples} packets)");
        }
    }
}
