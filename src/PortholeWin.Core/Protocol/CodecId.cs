using System.Buffers.Binary;

namespace PortholeWin.Core.Protocol;

/// <summary>Codec identifier sent by scrcpy-server right after the 64-byte device name.</summary>
public enum CodecId : uint
{
    /// <summary>H.264 / AVC — ASCII "h264".</summary>
    H264 = 0x68323634,

    /// <summary>H.265 / HEVC — ASCII "h265".</summary>
    H265 = 0x68323635,

    /// <summary>AV1 — ASCII "av1".</summary>
    Av1 = 0x68323631,
}

public static class CodecIds
{
    public static bool TryParse(uint raw, out CodecId codec)
    {
        switch (raw)
        {
            case (uint)CodecId.H264:
            case (uint)CodecId.H265:
            case (uint)CodecId.Av1:
                codec = (CodecId)raw;
                return true;
            default:
                codec = default;
                return false;
        }
    }

    public static string ToDisplayName(this CodecId codec) => codec switch
    {
        CodecId.H264 => "h264",
        CodecId.H265 => "h265",
        CodecId.Av1 => "av1",
        _ => $"0x{(uint)codec:x8}",
    };
}
