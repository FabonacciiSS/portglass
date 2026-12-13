using PortholeWin.Core.Protocol;
using Xunit;

namespace PortholeWin.Core.Tests;

public class VideoHeaderTests
{
    // Real headers captured from a HUAWEI Mate 40 Pro (scrcpy-server 5.0.1, h264).
    private const string SessionHex = "80000000 0000028c 000005a0"; // 652x1440
    private const string ConfigHex = "40000000 00000000 0000001e";  // 30 bytes, pts 0
    private const string KeyHex = "20000002 8f55e5e1 00015351";     // pts 0x28f55e5e1, 86865 bytes
    private const string FrameHex = "00000002 8f567332 000001e3";   // pts 0x28f567332, 483 bytes

    private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", string.Empty));

    [Fact]
    public void Parses_session_packet_without_payload()
    {
        Assert.True(VideoHeader.TryParse(Hex(SessionHex), out var header));

        Assert.Equal(VideoPacketKind.Session, header.Kind);
        Assert.Equal(652, header.Width);
        Assert.Equal(1440, header.Height);
        Assert.False(header.HasPayload);
        Assert.False(header.IsClientResize);
    }

    [Fact]
    public void Parses_config_packet_with_zero_pts()
    {
        Assert.True(VideoHeader.TryParse(Hex(ConfigHex), out var header));

        Assert.Equal(VideoPacketKind.Config, header.Kind);
        Assert.Equal(30, header.Size);
        Assert.Equal(0, header.Pts);
        Assert.True(header.HasPayload);
    }

    [Fact]
    public void Parses_key_frame()
    {
        Assert.True(VideoHeader.TryParse(Hex(KeyHex), out var header));

        Assert.Equal(VideoPacketKind.KeyFrame, header.Kind);
        Assert.Equal(0x28F55E5E1, header.Pts);
        Assert.Equal(0x15351, header.Size);
    }

    [Fact]
    public void Parses_inter_frame()
    {
        Assert.True(VideoHeader.TryParse(Hex(FrameHex), out var header));

        Assert.Equal(VideoPacketKind.Frame, header.Kind);
        Assert.Equal(0x28F567332, header.Pts);
        Assert.Equal(0x1E3, header.Size);
    }

    [Fact]
    public void Keyframe_to_interframe_delta_is_microseconds()
    {
        VideoHeader.TryParse(Hex(KeyHex), out var key);
        VideoHeader.TryParse(Hex(FrameHex), out var frame);

        // 0x8d51 = 36177 us ~= 36 ms, i.e. ~28 fps on a nearly static screen.
        Assert.Equal(36_177, frame.Pts - key.Pts);
    }

    [Fact]
    public void Rejects_short_buffer()
    {
        Assert.False(VideoHeader.TryParse(new byte[11], out _));
        Assert.True(VideoHeader.TryParse(new byte[12], out _));
    }

    [Fact]
    public void Parses_nul_padded_device_name()
    {
        var field = new byte[VideoHeader.DeviceNameBytes];
        "OCE-AN10"u8.CopyTo(field);

        Assert.Equal("OCE-AN10", VideoHeader.ParseDeviceName(field));
    }

    [Fact]
    public void Parses_device_name_when_field_is_full()
    {
        var field = new byte[VideoHeader.DeviceNameBytes];
        Array.Fill(field, (byte)'A');

        Assert.Equal(new string('A', VideoHeader.DeviceNameBytes), VideoHeader.ParseDeviceName(field));
    }
}

public class ScidTests
{
    [Theory]
    [InlineData("5f718a01")]
    [InlineData("00000001")]
    [InlineData("7fffffff")]
    public void Accepts_31_bit_scids(string text)
    {
        Assert.True(Scid.TryParse(text, out int value));
        Assert.Equal(text, Scid.Format(value));
    }

    [Theory]
    [InlineData("9cce89be")] // > 0x7fffffff -> Integer.parseInt throws on device
    [InlineData("80000000")]
    [InlineData("00000000")]
    [InlineData("deadbeef")]
    [InlineData("xyz12345")]
    [InlineData("1234")]
    public void Rejects_invalid_scids(string text)
    {
        Assert.False(Scid.TryParse(text, out _));
    }

    [Fact]
    public void Random_scids_are_always_valid()
    {
        for (int i = 0; i < 500; i++)
        {
            string text = Scid.CreateRandom();
            Assert.Equal(Scid.Length, text.Length);
            Assert.True(Scid.TryParse(text, out int value));
            Assert.InRange(value, 1, Scid.MaxValue);
        }
    }

    [Fact]
    public void Parses_codec_id_from_handshake()
    {
        // ASCII "h264"
        var raw = new byte[] { 0x68, 0x32, 0x36, 0x34 };
        Assert.Equal(CodecId.H264, Scid.ParseCodecId(raw));
        Assert.Equal("h264", Scid.ParseCodecId(raw).ToDisplayName());
    }

    [Fact]
    public void Rejects_unknown_codec_id()
    {
        Assert.Throws<InvalidDataException>(() => Scid.ParseCodecId(new byte[] { 0, 0, 0, 1 }));
    }
}
