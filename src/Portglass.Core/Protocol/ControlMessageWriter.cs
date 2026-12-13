using System.Buffers.Binary;
using System.Text;

namespace Portglass.Core.Protocol;

public enum AndroidMotionAction : byte
{
    Down = 0,
    Up = 1,
    Move = 2,
    Cancel = 3,
    Outside = 4,
    PointerDown = 5,
    PointerUp = 6,
}

public enum AndroidKeyAction : byte
{
    Down = 0,
    Up = 1,
}

[Flags]
public enum AndroidButton
{
    None = 0,
    Primary = 1,
    Secondary = 2,
    Tertiary = 4,
    Back = 8,
    Forward = 16,
}

[Flags]
public enum AndroidMetaState
{
    None = 0,
    ShiftLeft = 0x0040,
    ShiftRight = 0x0080,
    AltLeft = 0x0010,
    AltRight = 0x0020,
    CtrlLeft = 0x1000,
    CtrlRight = 0x2000,
    MetaLeft = 0x10000,
    MetaRight = 0x20000,
}

/// <summary>
/// Writes client → device control messages.
/// </summary>
/// <remarks>
/// Byte layout verified against scrcpy 5.0.1 <c>ControlMessageReader.parse*</c>. All integers
/// are big-endian. A bare type byte is a complete message for the "empty" commands.
/// </remarks>
public sealed class ControlMessageWriter(Stream stream)
{
    public const ushort MaxPressure = 0xFFFF;

    /// <summary>One "unit" of scroll: the server divides the i16 by 2048 to get 1.0.</summary>
    public const short ScrollUnit = 2048;

    private readonly Stream _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    private readonly object _gate = new();

    public void InjectKeycode(AndroidKeyAction action, int keycode, int repeat = 0, AndroidMetaState metaState = AndroidMetaState.None)
    {
        Span<byte> buffer = stackalloc byte[14];
        buffer[0] = 0; // TYPE_INJECT_KEYCODE
        buffer[1] = (byte)action;
        BinaryPrimitives.WriteInt32BigEndian(buffer[2..], keycode);
        BinaryPrimitives.WriteInt32BigEndian(buffer[6..], repeat);
        BinaryPrimitives.WriteInt32BigEndian(buffer[10..], (int)metaState);
        Send(buffer);
    }

    public void InjectText(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var buffer = new byte[5 + utf8.Length];
        buffer[0] = 1; // TYPE_INJECT_TEXT
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(1), utf8.Length);
        utf8.CopyTo(buffer, 5);
        Send(buffer);
    }

    public void InjectTouch(
        AndroidMotionAction action,
        int x,
        int y,
        int screenWidth,
        int screenHeight,
        ushort pressure = MaxPressure,
        AndroidButton actionButton = AndroidButton.None,
        AndroidButton buttons = AndroidButton.Primary,
        long pointerId = -1) // -1 = POINTER_ID_MOUSE
    {
        Span<byte> buffer = stackalloc byte[32];
        buffer[0] = 2; // TYPE_INJECT_TOUCH_EVENT
        buffer[1] = (byte)action;
        BinaryPrimitives.WriteInt64BigEndian(buffer[2..], pointerId);
        BinaryPrimitives.WriteInt32BigEndian(buffer[10..], x);
        BinaryPrimitives.WriteInt32BigEndian(buffer[14..], y);
        BinaryPrimitives.WriteUInt16BigEndian(buffer[18..], (ushort)screenWidth);
        BinaryPrimitives.WriteUInt16BigEndian(buffer[20..], (ushort)screenHeight);
        BinaryPrimitives.WriteUInt16BigEndian(buffer[22..], pressure);
        BinaryPrimitives.WriteInt32BigEndian(buffer[24..], (int)actionButton);
        BinaryPrimitives.WriteInt32BigEndian(buffer[28..], (int)buttons);
        Send(buffer);
    }

    public void InjectScroll(
        int x,
        int y,
        int screenWidth,
        int screenHeight,
        short horizontal,
        short vertical,
        AndroidButton buttons = AndroidButton.None)
    {
        Span<byte> buffer = stackalloc byte[21];
        buffer[0] = 3; // TYPE_INJECT_SCROLL_EVENT
        BinaryPrimitives.WriteInt32BigEndian(buffer[1..], x);
        BinaryPrimitives.WriteInt32BigEndian(buffer[5..], y);
        BinaryPrimitives.WriteUInt16BigEndian(buffer[9..], (ushort)screenWidth);
        BinaryPrimitives.WriteUInt16BigEndian(buffer[11..], (ushort)screenHeight);
        BinaryPrimitives.WriteInt16BigEndian(buffer[13..], horizontal);
        BinaryPrimitives.WriteInt16BigEndian(buffer[15..], vertical);
        BinaryPrimitives.WriteInt32BigEndian(buffer[17..], (int)buttons);
        Send(buffer);
    }

    public void BackOrScreenOn(AndroidKeyAction action)
    {
        Span<byte> buffer = stackalloc byte[2];
        buffer[0] = 4; // TYPE_BACK_OR_SCREEN_ON
        buffer[1] = (byte)action;
        Send(buffer);
    }

    public void ExpandNotificationPanel() => Send([5]);
    public void ExpandSettingsPanel() => Send([6]);
    public void CollapsePanels() => Send([7]);

    public void GetClipboard(int copyKey = 0)
    {
        Span<byte> buffer = stackalloc byte[2];
        buffer[0] = 8; // TYPE_GET_CLIPBOARD
        buffer[1] = (byte)copyKey;
        Send(buffer);
    }

    public void SetClipboard(long sequence, string text, bool paste)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var buffer = new byte[14 + utf8.Length];
        buffer[0] = 9; // TYPE_SET_CLIPBOARD
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(1), sequence);
        buffer[9] = paste ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(10), utf8.Length);
        utf8.CopyTo(buffer, 14);
        Send(buffer);
    }

    public void SetDisplayPower(bool on)
    {
        Span<byte> buffer = stackalloc byte[2];
        buffer[0] = 10; // TYPE_SET_DISPLAY_POWER
        buffer[1] = on ? (byte)1 : (byte)0;
        Send(buffer);
    }

    public void RotateDevice() => Send([11]);

    /// <summary>
    /// Asks the server to restart the encoder and emit a fresh keyframe. Used after the device
    /// leaves the lock screen, where the captured surface may have been black and the encoder
    /// idle.
    /// </summary>
    public void ResetVideo() => Send([17]);

    /// <summary>
    /// Registers a virtual HID keyboard. Unlike INJECT_KEYCODE, UHID events come from a
    /// kernel HID device, so the lock screen accepts them - this is what makes typing a PIN
    /// from the PC possible (scrcpy's <c>--keyboard=uhid</c>).
    /// </summary>
    public void UhidCreate(int id, ushort vendorId, ushort productId, string name, ReadOnlySpan<byte> reportDescriptor)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        var buffer = new byte[1 + 2 + 2 + 2 + 1 + nameBytes.Length + 2 + reportDescriptor.Length];

        buffer[0] = 12; // TYPE_UHID_CREATE
        int o = 1;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(o), (ushort)id); o += 2;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(o), vendorId); o += 2;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(o), productId); o += 2;
        buffer[o++] = (byte)nameBytes.Length;
        nameBytes.CopyTo(buffer, o); o += nameBytes.Length;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(o), (ushort)reportDescriptor.Length); o += 2;
        reportDescriptor.CopyTo(buffer.AsSpan(o));

        Send(buffer);
    }

    public void UhidInput(int id, ReadOnlySpan<byte> report)
    {
        var buffer = new byte[1 + 2 + 2 + report.Length];
        buffer[0] = 13; // TYPE_UHID_INPUT
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(1), (ushort)id);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(3), (ushort)report.Length);
        report.CopyTo(buffer.AsSpan(5));

        Send(buffer);
    }

    public void UhidDestroy(int id)
    {
        var buffer = new byte[3];
        buffer[0] = 14; // TYPE_UHID_DESTROY
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(1), (ushort)id);
        Send(buffer);
    }

    private void Send(ReadOnlySpan<byte> message)
    {
        lock (_gate)
        {
            _stream.Write(message);
            _stream.Flush();
        }
    }
}
