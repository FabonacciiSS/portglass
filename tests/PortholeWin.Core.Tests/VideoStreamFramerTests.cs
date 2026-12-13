using PortholeWin.Core.Protocol;
using Xunit;

namespace PortholeWin.Core.Tests;

public class VideoStreamFramerTests
{
    private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", string.Empty));

    private static byte[] BuildStream()
    {
        using var ms = new MemoryStream();

        // session: 652x1440, no payload
        ms.Write(Hex("80000000 0000028c 000005a0"));

        // config: 4-byte payload
        ms.Write(Hex("40000000 00000000 00000004"));
        ms.Write(new byte[] { 0x00, 0x00, 0x00, 0x01 });

        // keyframe: 6-byte payload
        ms.Write(Hex("20000002 8f55e5e1 00000006"));
        ms.Write(new byte[] { 1, 2, 3, 4, 5, 6 });

        // inter frame: 2-byte payload
        ms.Write(Hex("00000002 8f567332 00000002"));
        ms.Write(new byte[] { 7, 8 });

        return ms.ToArray();
    }

    [Fact]
    public void Reads_all_packets_in_order()
    {
        var framer = new VideoStreamFramer(new MemoryStream(BuildStream()));

        var session = framer.TryReadHeader();
        Assert.NotNull(session);
        Assert.Equal(VideoPacketKind.Session, session!.Value.Kind);
        Assert.Equal(652, session.Value.Width);
        Assert.Equal(1440, session.Value.Height);
        Assert.Empty(framer.ReadPayload(session.Value));

        var config = framer.TryReadHeader();
        Assert.Equal(VideoPacketKind.Config, config!.Value.Kind);
        Assert.Equal(4, framer.ReadPayload(config.Value).Length);

        var key = framer.TryReadHeader();
        Assert.Equal(VideoPacketKind.KeyFrame, key!.Value.Kind);
        Assert.Equal(6, framer.ReadPayload(key.Value).Length);

        var frame = framer.TryReadHeader();
        Assert.Equal(VideoPacketKind.Frame, frame!.Value.Kind);
        Assert.Equal(2, framer.ReadPayload(frame.Value).Length);

        Assert.Null(framer.TryReadHeader());
    }

    [Fact]
    public async Task Reads_all_packets_asynchronously()
    {
        var framer = new VideoStreamFramer(new MemoryStream(BuildStream()));
        var kinds = new List<VideoPacketKind>();

        while (true)
        {
            var header = await framer.TryReadHeaderAsync();
            if (header is null)
            {
                break;
            }

            kinds.Add(header.Value.Kind);
            var payload = await framer.ReadPayloadAsync(header.Value);
            Assert.Equal(header.Value.Size, payload.Length);
        }

        Assert.Equal(
            new[] { VideoPacketKind.Session, VideoPacketKind.Config, VideoPacketKind.KeyFrame, VideoPacketKind.Frame },
            kinds);
    }

    [Fact]
    public void Truncated_payload_throws()
    {
        var data = Hex("00000002 8f567332 00000010"); // claims 16 bytes, gives 2
        var framer = new VideoStreamFramer(new MemoryStream(data.Concat(new byte[] { 1, 2 }).ToArray()));

        var header = framer.TryReadHeader();
        Assert.NotNull(header);
        Assert.Throws<EndOfStreamException>(() => framer.ReadPayload(header!.Value));
    }

    [Fact]
    public void Implausible_size_is_rejected()
    {
        // 0x7fffffff bytes would be a desynchronised stream
        var framer = new VideoStreamFramer(new MemoryStream(Hex("00000002 8f567332 7fffffff")));

        Assert.Throws<InvalidDataException>(() => framer.TryReadHeader());
    }
}
