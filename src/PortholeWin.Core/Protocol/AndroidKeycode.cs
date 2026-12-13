namespace PortholeWin.Core.Protocol;

/// <summary>Android <c>KeyEvent.KEYCODE_*</c> values used by the client.</summary>
public static class AndroidKeycode
{
    public const int Home = 3;
    public const int Back = 4;
    public const int Call = 5;
    public const int EndCall = 6;

    public const int Digit0 = 7;   // .. Digit9 = 16
    public const int Digit9 = 16;

    public const int DpadUp = 19;
    public const int DpadDown = 20;
    public const int DpadLeft = 21;
    public const int DpadRight = 22;
    public const int DpadCenter = 23;

    public const int VolumeUp = 24;
    public const int VolumeDown = 25;
    public const int Power = 26;

    public const int A = 29;       // .. Z = 54
    public const int Z = 54;

    public const int Comma = 55;
    public const int Period = 56;

    public const int Tab = 61;
    public const int Space = 62;
    public const int Enter = 66;
    public const int Backspace = 67;

    public const int Grave = 68;
    public const int Minus = 69;
    public const int EqualSign = 70;
    public const int LeftBracket = 71;
    public const int RightBracket = 72;
    public const int Backslash = 73;
    public const int Semicolon = 74;
    public const int Apostrophe = 75;
    public const int Slash = 76;

    public const int Menu = 82;
    public const int PageUp = 92;
    public const int PageDown = 93;

    public const int Escape = 111;
    public const int ForwardDelete = 112;
    public const int CtrlLeft = 113;
    public const int CapsLock = 115;
    public const int MetaLeft = 117;

    public const int MoveHome = 122;
    public const int MoveEnd = 123;
    public const int Insert = 124;

    public const int F1 = 131;     // .. F12 = 142
    public const int F12 = 142;

    public const int NumLock = 143;
    public const int AppSwitch = 187;

    private static readonly Dictionary<string, int> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["home"] = Home,
        ["back"] = Back,
        ["app_switch"] = AppSwitch,
        ["menu"] = Menu,
        ["enter"] = Enter,
        ["tab"] = Tab,
        ["space"] = Space,
        ["escape"] = Escape,
        ["del"] = Backspace,
        ["backspace"] = Backspace,
        ["forward_del"] = ForwardDelete,
        ["delete"] = ForwardDelete,
        ["insert"] = Insert,
        ["page_up"] = PageUp,
        ["page_down"] = PageDown,
        ["move_home"] = MoveHome,
        ["move_end"] = MoveEnd,
        ["equals"] = EqualSign,
        ["up"] = DpadUp,
        ["down"] = DpadDown,
        ["left"] = DpadLeft,
        ["right"] = DpadRight,
        ["center"] = DpadCenter,
        ["power"] = Power,
        ["volume_up"] = VolumeUp,
        ["volume_down"] = VolumeDown,
    };

    public static bool TryParse(string name, out int keycode)
    {
        if (ByName.TryGetValue(name, out keycode))
        {
            return true;
        }

        if (name.Length == 1)
        {
            char c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z')
            {
                keycode = A + (c - 'A');
                return true;
            }

            if (c is >= '0' and <= '9')
            {
                keycode = Digit0 + (c - '0');
                return true;
            }
        }

        keycode = 0;
        return false;
    }
}
