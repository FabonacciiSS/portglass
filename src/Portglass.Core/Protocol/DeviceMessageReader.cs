using System.Buffers.Binary;
using System.Text;

namespace Portglass.Core.Protocol;

public enum DeviceMessageType : byte
{
    Clipboard = 0,
    AckClipboard = 1,
    UhidOutput = 2,
}

/// <summary>A message pushed by the device on the control socket.</summary>
public abstract record DeviceMessage
{
    public abstract DeviceMessageType Type { get; }
}

/// <summary>The device clipboard changed, or a GET_CLIPBOARD request was answered.</summary>
public sealed record ClipboardMessage(string Text) : DeviceMessage
{
    public override DeviceMessageType Type => DeviceMessageType.Clipboard;
}

/// <summary>Acknowledgement for a SET_CLIPBOARD we sent.</summary>
public sealed record ClipboardAckMessage(long Sequence) : DeviceMessage
{
    public override DeviceMessageType Type => DeviceMessageType.AckClipboard;
}

/// <summary>Raw HID output report (only used with the UHID keyboard path).</summary>
public sealed record UhidOutputMessage(int Id, byte[] Data) : DeviceMessage
{
    public override DeviceMessageType Type => DeviceMessageType.UhidOutput;
}

/// <summary>
/// Reads device → client messages.
/// </summary>
/// <remarks>
/// Layout verified against scrcpy 5.0.1 <c>DeviceMessageWriter.write</c>:
/// <code>
/// CLIPBOARD     type(1) length(4) utf8
/// ACK_CLIPBOARD type(1) sequence(8)
/// UHID_OUTPUT   type(1) id(2) length(2) data
/// </code>
/// The server caps clipboard text at 256 KiB - 5.
/// </remarks>
public sealed class DeviceMessageReader(Stream stream)
{
    public const int MaxClipboardBytes = (1 << 18) - 5;

    private readonly Stream _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    private readonly byte[] _scratch = new byte[8];

    /// <summary>Returns the next message, or <c>null</c> when the socket closed.</summary>
    public async ValueTask<DeviceMessage?> TryReadAsync(CancellationToken cancellationToken = default)
    {
        int type = await ReadByteAsync(cancellationToken).ConfigureAwait(false);
        if (type < 0)
        {
            return null;
        }

        switch ((DeviceMessageType)type)
        {
            case DeviceMessageType.Clipboard:
            {
                int length = await ReadInt32Async(cancellationToken).ConfigureAwait(false);
                if (length < 0 || length > MaxClipboardBytes)
                {
                    throw new InvalidDataException($"implausible clipboard length {length}");
                }

                if (length == 0)
                {
                    return new ClipboardMessage(string.Empty);
                }

                var buffer = new byte[length];
                await _stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
                return new ClipboardMessage(Encoding.UTF8.GetString(buffer));
            }

            case DeviceMessageType.AckClipboard:
            {
                await _stream.ReadExactlyAsync(_scratch.AsMemory(0, 8), cancellationToken).ConfigureAwait(false);
                return new ClipboardAckMessage(BinaryPrimitives.ReadInt64BigEndian(_scratch));
            }

            case DeviceMessageType.UhidOutput:
            {
                await _stream.ReadExactlyAsync(_scratch.AsMemory(0, 4), cancellationToken).ConfigureAwait(false);
                int id = BinaryPrimitives.ReadUInt16BigEndian(_scratch);
                int length = BinaryPrimitives.ReadUInt16BigEndian(_scratch.AsSpan(2));
                var data = new byte[length];
                await _stream.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
                return new UhidOutputMessage(id, data);
            }

            default:
                throw new InvalidDataException($"unknown device message type {type}");
        }
    }

    private async ValueTask<int> ReadByteAsync(CancellationToken cancellationToken)
    {
        byte[] one = new byte[1];
        int read = await _stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
        return read == 0 ? -1 : one[0];
    }

    private async ValueTask<int> ReadInt32Async(CancellationToken cancellationToken)
    {
        await _stream.ReadExactlyAsync(_scratch.AsMemory(0, 4), cancellationToken).ConfigureAwait(false);
        return BinaryPrimitives.ReadInt32BigEndian(_scratch);
    }
}
