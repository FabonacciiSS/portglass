using System.Buffers.Binary;

namespace PortholeWin.Core.Protocol;

/// <summary>
/// Session id (<c>scid</c>) used to tag the <c>adb reverse</c> rule and the server process.
/// </summary>
/// <remarks>
/// scrcpy-server parses it with <c>Integer.parseInt(value, 0x10)</c> into a signed 32-bit
/// field and rejects anything above <see cref="MaxValue"/> (0x7FFFFFFF) or below -1.
/// A random 32-bit value has a ~50% chance of being rejected, which is an easy bug to ship.
/// </remarks>
public static class Scid
{
    public const int MaxValue = 0x7FFFFFFF;
    public const int Length = 8;

    /// <summary>Creates a random 31-bit scid formatted as 8 lowercase hex chars.</summary>
    public static string CreateRandom(Random? random = null)
    {
        random ??= Random.Shared;

        // 0x7FFFFFFF is int.MaxValue, so use the 64-bit overload to keep the upper bound exclusive.
        int value = (int)random.NextInt64(1, (long)MaxValue + 1);
        return Format(value);
    }

    public static string Format(int value)
    {
        if (value < 1 || value > MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"scid must be 1..{MaxValue}");
        }

        return value.ToString("x8");
    }

    /// <summary>Parses an 8-char hex scid, rejecting values the device would reject.</summary>
    public static bool TryParse(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text) || text.Length != Length)
        {
            return false;
        }

        Span<char> lower = stackalloc char[Length];
        for (int i = 0; i < Length; i++)
        {
            char c = text[i];
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }

            lower[i] = char.ToLowerInvariant(c);
        }

        if (!uint.TryParse(lower, System.Globalization.NumberStyles.HexNumber, null, out uint raw))
        {
            return false;
        }

        if (raw > MaxValue || raw == 0)
        {
            return false;
        }

        value = (int)raw;
        return true;
    }

    /// <summary>Reads the 4-byte big-endian codec id that follows the device name.</summary>
    public static CodecId ParseCodecId(ReadOnlySpan<byte> buffer)
        => BinaryPrimitives.ReadUInt32BigEndian(buffer) is var raw && CodecIds.TryParse(raw, out var codec)
            ? codec
            : throw new InvalidDataException($"unknown scrcpy codec id 0x{raw:x8}");
}
