using System.Diagnostics;
using System.Text;
using PortholeWin.Core.Protocol;
using PortholeWin.Media;

Console.OutputEncoding = Encoding.UTF8;

string? input = null;
string outDir = Path.Combine("build", "probe");
int maxFrames = 3;
bool software = false;
string? ffmpegRoot = null;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--input": input = args[++i]; break;
        case "--out": outDir = args[++i]; break;
        case "--frames": maxFrames = int.Parse(args[++i]); break;
        case "--software": software = true; break;
        case "--ffmpeg": ffmpegRoot = args[++i]; break;
        case "-h" or "--help":
            PrintHelp();
            return 0;
        default:
            Console.Error.WriteLine($"unknown argument: {args[i]}");
            PrintHelp();
            return 2;
    }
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

string? root = ResolveFfmpegRoot(ffmpegRoot);
if (root is null)
{
    Console.Error.WriteLine("ffmpeg DLLs not found. Put avcodec-*.dll etc. in vendor/ffmpeg/bin or pass --ffmpeg <dir>");
    return 3;
}

Console.WriteLine($"ffmpeg   {root}");

if (!FfmpegVideoDecoder.TryCreate(!software, root, out var decoder, out string error))
{
    Console.Error.WriteLine($"decoder creation failed: {error}");
    return 4;
}

using (decoder)
{
    Console.WriteLine($"decoder  {decoder!.CodecName}  hw={(decoder.IsHardware ? "d3d11va" : "software")}");

    Directory.CreateDirectory(outDir);
    using var stream = File.OpenRead(input);
    var framer = new VideoStreamFramer(stream);

    int width = 0, height = 0, packets = 0, configs = 0, frames = 0, saved = 0;
    long firstPts = -1, lastPts = -1;
    var decodeTicks = 0L;
    var decodeSamples = 0;
    byte[]? pendingConfig = null;

    VideoHeader? header;
    while ((header = framer.TryReadHeader()) is not null)
    {
        var h = header.Value;
        if (h.Kind == VideoPacketKind.Session)
        {
            width = h.Width;
            height = h.Height;
            Console.WriteLine($"session  {width}x{height}");
            continue;
        }

        byte[] payload = framer.ReadPayload(h);

        if (h.Kind == VideoPacketKind.Config)
        {
            // scrcpy delivers SPS/PPS as its own "config" packet. Parameter sets alone are
            // not a valid access unit, so hold them and glue them onto the next frame.
            configs++;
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

        packets++;
        var sw = Stopwatch.StartNew();
        var produced = decoder.Decode(payload, h.Pts);
        sw.Stop();
        decodeTicks += sw.ElapsedTicks;
        decodeSamples++;

        foreach (var frame in produced)
        {
            frames++;
            if (firstPts < 0)
            {
                firstPts = frame.PtsMicroseconds;
            }

            lastPts = frame.PtsMicroseconds;

            if (saved < maxFrames)
            {
                string path = Path.Combine(outDir, $"frame_{saved:000}.bgra");
                File.WriteAllBytes(path, frame.Bgra);
                File.WriteAllText(
                    Path.Combine(outDir, $"frame_{saved:000}.txt"),
                    $"{frame.Width}x{frame.Height}\n");
                Console.WriteLine($"frame    #{saved} {frame.Width}x{frame.Height} pts={frame.PtsMicroseconds} -> {path}");
                saved++;
            }
        }
    }

    foreach (var frame in decoder.Flush())
    {
        frames++;
        lastPts = frame.PtsMicroseconds;
    }

    Console.WriteLine();
    Console.WriteLine($"packets  {packets} (config {configs})");
    Console.WriteLine($"frames   {frames}");
    if (frames > 0 && lastPts > firstPts)
    {
        double seconds = (lastPts - firstPts) / 1_000_000.0;
        Console.WriteLine($"span     {seconds:F2}s  ~{frames / seconds:F1} fps");
    }

    if (decodeSamples > 0)
    {
        double avgMs = decodeTicks * 1000.0 / Stopwatch.Frequency / decodeSamples;
        Console.WriteLine($"decode   {avgMs:F2} ms/packet avg ({decodeSamples} packets)");
    }

    if (saved > 0)
    {
        Console.WriteLine();
        Console.WriteLine("to view the saved frames:");
        Console.WriteLine($"  ffmpeg -f rawvideo -pix_fmt bgra -s {width}x{height} -i {Path.Combine(outDir, "frame_000.bgra")} {Path.Combine(outDir, "frame_000.png")}");
    }
}

return 0;

static void PrintHelp()
{
    Console.WriteLine("""
        PortholeWin.Probe — decode a raw scrcpy capture with libavcodec

          --input <raw.bin>   capture produced by: python tools/spike.py --capture-raw
          --out <dir>         where to write BGRA frames (default build/probe)
          --frames <n>        how many frames to save (default 3)
          --software          force software decoding
          --ffmpeg <dir>      directory with avcodec-*.dll (default: vendor/ffmpeg/bin)
        """);
}

static string? ResolveFfmpegRoot(string? explicitPath)
{
    if (!string.IsNullOrWhiteSpace(explicitPath))
    {
        return Directory.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;
    }

    string? env = Environment.GetEnvironmentVariable("PORTHOLE_FFMPEG");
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
