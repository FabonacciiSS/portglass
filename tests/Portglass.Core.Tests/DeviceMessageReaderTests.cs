using System.Text;
using Portglass.Core.Protocol;
using Xunit;

namespace Portglass.Core.Tests;

public class DeviceMessageReaderTests
{
    private static DeviceMessageReader Reader(byte[] bytes) => new(new MemoryStream(bytes));

    private static byte[] ClipboardPayload(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var buffer = new byte[5 + utf8.Length];
        buffer[0] = 0; // TYPE_CLIPBOARD
        buffer[1] = (byte)(utf8.Length >> 24);
        buffer[2] = (byte)(utf8.Length >> 16);
        buffer[3] = (byte)(utf8.Length >> 8);
        buffer[4] = (byte)utf8.Length;
        utf8.CopyTo(buffer, 5);
        return buffer;
    }

    [Fact]
    public async Task Reads_clipboard_text()
    {
        var reader = Reader(ClipboardPayload("你好 hello"));

        DeviceMessage? message = await reader.TryReadAsync();

        var clipboard = Assert.IsType<ClipboardMessage>(message);
        Assert.Equal("你好 hello", clipboard.Text);
        Assert.Equal(DeviceMessageType.Clipboard, clipboard.Type);
    }

    [Fact]
    public async Task Reads_empty_clipboard()
    {
        var reader = Reader(ClipboardPayload(string.Empty));

        var clipboard = Assert.IsType<ClipboardMessage>(await reader.TryReadAsync());
        Assert.Equal(string.Empty, clipboard.Text);
    }

    [Fact]
    public async Task Reads_clipboard_ack()
    {
        var bytes = new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 42 };
        var reader = Reader(bytes);

        var ack = Assert.IsType<ClipboardAckMessage>(await reader.TryReadAsync());
        Assert.Equal(42, ack.Sequence);
    }

    [Fact]
    public async Task Reads_uhid_output()
    {
        var bytes = new byte[] { 2, 0, 7, 0, 3, 0xAA, 0xBB, 0xCC };
        var reader = Reader(bytes);

        var output = Assert.IsType<UhidOutputMessage>(await reader.TryReadAsync());
        Assert.Equal(7, output.Id);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, output.Data);
    }

    [Fact]
    public async Task Reads_consecutive_messages()
    {
        var bytes = ClipboardPayload("a").Concat(ClipboardPayload("b")).ToArray();
        var reader = Reader(bytes);

        Assert.Equal("a", ((ClipboardMessage)(await reader.TryReadAsync())!).Text);
        Assert.Equal("b", ((ClipboardMessage)(await reader.TryReadAsync())!).Text);
        Assert.Null(await reader.TryReadAsync());
    }

    [Fact]
    public async Task Returns_null_on_closed_stream()
    {
        Assert.Null(await Reader(Array.Empty<byte>()).TryReadAsync());
    }

    [Fact]
    public async Task Rejects_implausible_length()
    {
        // length = 0x7FFFFFFF
        var bytes = new byte[] { 0, 0x7F, 0xFF, 0xFF, 0xFF };
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Reader(bytes).TryReadAsync());
    }

    [Fact]
    public async Task Rejects_unknown_type()
    {
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Reader(new byte[] { 9 }).TryReadAsync());
    }

    [Fact]
    public async Task Truncated_payload_throws()
    {
        var bytes = new byte[] { 0, 0, 0, 0, 10, (byte)'x' };
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await Reader(bytes).TryReadAsync());
    }
}
