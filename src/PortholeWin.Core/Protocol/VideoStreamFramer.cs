namespace PortholeWin.Core.Protocol;

/// <summary>
/// Reads scrcpy video packets from a connected stream: a 12-byte <see cref="VideoHeader"/>
/// followed by <see cref="VideoHeader.Size"/> payload bytes (Annex-B for h264/h265).
/// </summary>
public sealed class VideoStreamFramer
{
    /// <summary>Guard against a desynchronised stream allocating gigabytes.</summary>
    public const int MaxPayloadBytes = 64 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly byte[] _headerBuffer = new byte[VideoHeader.SizeBytes];

    public VideoStreamFramer(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    /// <summary>Reads the next header, or <c>null</c> when the stream ended cleanly.</summary>
    public async ValueTask<VideoHeader?> TryReadHeaderAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _stream.ReadExactlyAsync(_headerBuffer, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            return null;
        }

        if (!VideoHeader.TryParse(_headerBuffer, out var header))
        {
            throw new InvalidDataException("truncated scrcpy packet header");
        }

        return Validate(header);
    }

    /// <summary>Reads exactly <paramref name="size"/> payload bytes for the given header.</summary>
    public async ValueTask<byte[]> ReadPayloadAsync(VideoHeader header, CancellationToken cancellationToken = default)
    {
        if (!header.HasPayload)
        {
            return Array.Empty<byte>();
        }

        var payload = new byte[header.Size];
        await _stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return payload;
    }

    /// <summary>Synchronous counterpart, used by tests and the console tool.</summary>
    public VideoHeader? TryReadHeader()
    {
        int read = 0;
        while (read < _headerBuffer.Length)
        {
            int n = _stream.Read(_headerBuffer, read, _headerBuffer.Length - read);
            if (n == 0)
            {
                return read == 0 ? null : throw new InvalidDataException("stream ended mid-header");
            }

            read += n;
        }

        return VideoHeader.TryParse(_headerBuffer, out var header)
            ? Validate(header)
            : throw new InvalidDataException("truncated scrcpy packet header");
    }

    private static VideoHeader Validate(VideoHeader header)
    {
        if (header.HasPayload && (header.Size < 0 || header.Size > MaxPayloadBytes))
        {
            throw new InvalidDataException($"implausible scrcpy packet size {header.Size} — stream desynchronised");
        }

        return header;
    }

    public byte[] ReadPayload(VideoHeader header)
    {
        if (!header.HasPayload)
        {
            return Array.Empty<byte>();
        }

        var payload = new byte[header.Size];
        int read = 0;
        while (read < payload.Length)
        {
            int n = _stream.Read(payload, read, payload.Length - read);
            if (n == 0)
            {
                throw new EndOfStreamException("stream ended mid-payload");
            }

            read += n;
        }

        return payload;
    }
}
