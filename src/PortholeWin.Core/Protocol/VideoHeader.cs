using System.Buffers.Binary;

namespace PortholeWin.Core.Protocol;

public enum VideoPacketKind
{
    /// <summary>Display geometry changed (also sent once at stream start). No payload.</summary>
    Session,

    /// <summary>Codec configuration (SPS/PPS). PTS is always 0.</summary>
    Config,

    /// <summary>Key frame (IDR).</summary>
    KeyFrame,

    /// <summary>Inter frame.</summary>
    Frame,
}

/// <summary>
/// The 12-byte header that precedes every packet on the scrcpy video socket.
/// </summary>
/// <remarks>
/// Layout verified against scrcpy 5.0.1 <c>Streamer.writeFrameMeta</c> / <c>writeSessionMeta</c>:
/// <code>
/// PACKET_FLAG_SESSION   = 1L &lt;&lt; 63   // byte0 bit7
/// PACKET_FLAG_CONFIG    = 1L &lt;&lt; 62   // byte0 bit6
/// PACKET_FLAG_KEY_FRAME = 1L &lt;&lt; 61   // byte0 bit5
/// pts = (byte0 &amp; 0x1F) &lt;&lt; 56 | bytes[1..7]   // microseconds since boot
/// </code>
/// Session packets reuse the same 12 bytes as <c>flags | width | height</c>.
/// </remarks>
public readonly record struct VideoHeader(
    VideoPacketKind Kind,
    long Pts,
    int Size,
    int Width,
    int Height,
    bool IsClientResize)
{
    public const int SizeBytes = 12;
    public const int DeviceNameBytes = 64;

    private const ulong SessionFlag = 1UL << 63;
    private const ulong ConfigFlag = 1UL << 62;
    private const ulong KeyFrameFlag = 1UL << 61;
    private const ulong PtsMask = KeyFrameFlag - 1; // 61 bits

    public bool HasPayload => Kind != VideoPacketKind.Session;

    public static bool TryParse(ReadOnlySpan<byte> buffer, out VideoHeader header)
    {
        if (buffer.Length < SizeBytes)
        {
            header = default;
            return false;
        }

        ulong raw = BinaryPrimitives.ReadUInt64BigEndian(buffer);

        if ((raw & SessionFlag) != 0)
        {
            int width = BinaryPrimitives.ReadInt32BigEndian(buffer[4..]);
            int height = BinaryPrimitives.ReadInt32BigEndian(buffer[8..]);
            // isClientResize lives in the low bit of the flags word, i.e. byte 3 bit 0.
            bool isClientResize = (buffer[3] & 0x01) != 0;
            header = new VideoHeader(VideoPacketKind.Session, 0, 0, width, height, isClientResize);
            return true;
        }

        int size = BinaryPrimitives.ReadInt32BigEndian(buffer[8..]);

        VideoPacketKind kind;
        long pts;
        if ((raw & ConfigFlag) != 0)
        {
            kind = VideoPacketKind.Config;
            pts = 0;
        }
        else
        {
            kind = (raw & KeyFrameFlag) != 0 ? VideoPacketKind.KeyFrame : VideoPacketKind.Frame;
            pts = (long)(raw & PtsMask);
        }

        header = new VideoHeader(kind, pts, size, 0, 0, false);
        return true;
    }

    /// <summary>Reads the NUL-padded, UTF-8 device name from the 64-byte handshake field.</summary>
    public static string ParseDeviceName(ReadOnlySpan<byte> field)
    {
        if (field.Length < DeviceNameBytes)
        {
            field = field[..Math.Min(field.Length, DeviceNameBytes)];
        }

        int end = field.IndexOf((byte)0);
        if (end < 0)
        {
            end = Math.Min(field.Length, DeviceNameBytes);
        }

        return System.Text.Encoding.UTF8.GetString(field[..end]);
    }
}
