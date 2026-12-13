namespace Portglass.Core.Protocol;

/// <summary>
/// A boot-protocol style USB HID keyboard, used through the UHID kernel module.
/// </summary>
/// <remarks>
/// This exists because plain <c>INJECT_KEYCODE</c> events are ignored by a secure lock screen,
/// while a virtual HID device is treated like a physical keyboard and is accepted there. That
/// is the only way to type a PIN from the PC (scrcpy calls it <c>--keyboard=uhid</c>).
///
/// The report is 8 bytes: modifiers, reserved, then six key slots. Keys are sent one at a time
/// and released with an all-zero report.
/// </remarks>
public static class HidKeyboard
{
    public const int ReportSize = 8;
    public const int DefaultId = 1;
    public const ushort VendorId = 0x1D6B;   // Linux Foundation
    public const ushort ProductId = 0x0104;  // multidevice keyboard
    public const string DeviceName = "Portglass Keyboard";

    // Modifier bits of the first report byte.
    public const byte ModifierLeftCtrl = 0x01;
    public const byte ModifierLeftShift = 0x02;
    public const byte ModifierLeftAlt = 0x04;
    public const byte ModifierLeftGui = 0x08;
    public const byte ModifierRightCtrl = 0x10;
    public const byte ModifierRightShift = 0x20;
    public const byte ModifierRightAlt = 0x40;
    public const byte ModifierRightGui = 0x80;

    /// <summary>Standard keyboard usage page (0x07) identifiers.</summary>
    public static class Usage
    {
        public const byte None = 0x00;
        public const byte Enter = 0x28;
        public const byte Escape = 0x29;
        public const byte Backspace = 0x2A;
        public const byte Tab = 0x2B;
        public const byte Space = 0x2C;
        public const byte Minus = 0x2D;
        public const byte Equal = 0x2E;
        public const byte LeftBracket = 0x2F;
        public const byte RightBracket = 0x30;
        public const byte Backslash = 0x31;
        public const byte Semicolon = 0x33;
        public const byte Apostrophe = 0x34;
        public const byte Grave = 0x35;
        public const byte Comma = 0x36;
        public const byte Period = 0x37;
        public const byte Slash = 0x38;
        public const byte CapsLock = 0x39;
        public const byte Delete = 0x4C;      // forward delete
        public const byte Insert = 0x49;
        public const byte Home = 0x4A;
        public const byte End = 0x4D;
        public const byte PageUp = 0x4B;
        public const byte PageDown = 0x4E;
        public const byte Right = 0x4F;
        public const byte Left = 0x50;
        public const byte Down = 0x51;
        public const byte Up = 0x52;
        public const byte NumLock = 0x53;

        /// <summary>Digits 1..9 are 0x1E..0x26, digit 0 is 0x27.</summary>
        public static byte Digit(int value) => value == 0 ? (byte)0x27 : (byte)(0x1D + value);

        /// <summary>Letters a..z are 0x04..0x1D.</summary>
        public static byte Letter(char letter)
        {
            char lower = char.ToLowerInvariant(letter);
            return lower is >= 'a' and <= 'z' ? (byte)(0x04 + (lower - 'a')) : None;
        }

        /// <summary>Function keys F1..F12 are 0x3A..0x45.</summary>
        public static byte Function(int number) => number is >= 1 and <= 12 ? (byte)(0x3A + number - 1) : None;
    }

    /// <summary>The report descriptor registered with the kernel once per session.</summary>
    public static ReadOnlySpan<byte> ReportDescriptor =>
    [
        0x05, 0x01,        // Usage Page (Generic Desktop)
        0x09, 0x06,        // Usage (Keyboard)
        0xA1, 0x01,        // Collection (Application)
        0x05, 0x07,        //   Usage Page (Key Codes)
        0x19, 0xE0,        //   Usage Minimum (224)
        0x29, 0xE7,        //   Usage Maximum (231)
        0x15, 0x00,        //   Logical Minimum (0)
        0x25, 0x01,        //   Logical Maximum (1)
        0x75, 0x01,        //   Report Size (1)
        0x95, 0x08,        //   Report Count (8)
        0x81, 0x02,        //   Input (Data, Variable, Absolute) - modifier byte
        0x95, 0x01,        //   Report Count (1)
        0x75, 0x08,        //   Report Size (8)
        0x81, 0x01,        //   Input (Constant) - reserved byte
        0x95, 0x05,        //   Report Count (5)
        0x75, 0x01,        //   Report Size (1)
        0x05, 0x08,        //   Usage Page (LEDs)
        0x19, 0x01,        //   Usage Minimum (1)
        0x29, 0x05,        //   Usage Maximum (5)
        0x91, 0x02,        //   Output (Data, Variable, Absolute) - LED report
        0x95, 0x01,        //   Report Count (1)
        0x75, 0x03,        //   Report Size (3)
        0x91, 0x01,        //   Output (Constant) - LED padding
        0x95, 0x06,        //   Report Count (6)
        0x75, 0x08,        //   Report Size (8)
        0x15, 0x00,        //   Logical Minimum (0)
        0x25, 0x65,        //   Logical Maximum (101)
        0x05, 0x07,        //   Usage Page (Key Codes)
        0x19, 0x00,        //   Usage Minimum (0)
        0x29, 0x65,        //   Usage Maximum (101)
        0x81, 0x00,        //   Input (Data, Array) - six key slots
        0xC0,              // End Collection
    ];

    /// <summary>Writes an 8-byte report pressing a single key with the given modifiers.</summary>
    public static void WriteReport(Span<byte> report, byte modifiers, byte usage)
    {
        report[..ReportSize].Clear();
        report[0] = modifiers;
        report[2] = usage;
    }
}
