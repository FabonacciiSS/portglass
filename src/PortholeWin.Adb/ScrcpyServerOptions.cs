using PortholeWin.Core.Protocol;

namespace PortholeWin.Adb;

/// <summary>Parameters handed to <c>com.genymobile.scrcpy.Server</c> on the device.</summary>
public sealed record ScrcpyServerOptions
{
    /// <summary>
    /// Must stay a 31-bit non-negative hex value: the server parses it with
    /// <c>Integer.parseInt(value, 0x10)</c> into a signed int.
    /// </summary>
    public string Scid { get; init; } = PortholeWin.Core.Protocol.Scid.CreateRandom();

    public string ServerVersion { get; init; } = "5.0.1";

    public string RemoteJarPath { get; init; } = "/data/local/tmp/scrcpy-server.jar";

    public CodecId Codec { get; init; } = CodecId.H264;

    public int MaxSize { get; init; } = 1440;

    public int VideoBitRate { get; init; } = 8_000_000;

    public int MaxFps { get; init; } = 45;

    public bool StayAwake { get; init; } = true;

    public string LogLevel { get; init; } = "info";

    /// <summary>Name of the <c>adb reverse</c> rule, e.g. <c>scrcpy_5f718a01</c>.</summary>
    public string SocketName => $"scrcpy_{Scid}";

    /// <summary>
    /// The command passed to <c>adb shell</c>. The option is <c>video_bit_rate</c> — it was
    /// renamed from <c>bit_rate</c> in scrcpy 2.x and the old name is silently ignored.
    /// </summary>
    public string BuildServerCommand()
    {
        var parts = new List<string>
        {
            $"CLASSPATH={RemoteJarPath}",
            "app_process",
            "/",
            "com.genymobile.scrcpy.Server",
            ServerVersion,
            $"scid={Scid}",
            $"log_level={LogLevel}",
            "audio=false",
            $"stay_awake={(StayAwake ? "true" : "false")}",
            $"video_codec={Codec.ToDisplayName()}",
            $"max_size={MaxSize}",
            $"video_bit_rate={VideoBitRate}",
            $"max_fps={MaxFps}",
        };

        return string.Join(' ', parts);
    }
}
