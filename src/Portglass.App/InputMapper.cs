using Avalonia.Input;
using Portglass.Core.Protocol;

namespace Portglass.App;

/// <summary>Maps Avalonia input onto Android key codes and meta states.</summary>
public static class InputMapper
{
    public static AndroidMetaState ToMetaState(KeyModifiers modifiers)
    {
        AndroidMetaState meta = AndroidMetaState.None;

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            meta |= AndroidMetaState.ShiftLeft;
        }

        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            meta |= AndroidMetaState.CtrlLeft;
        }

        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            meta |= AndroidMetaState.AltLeft;
        }

        if (modifiers.HasFlag(KeyModifiers.Meta))
        {
            meta |= AndroidMetaState.MetaLeft;
        }

        return meta;
    }

    /// <summary>
    /// Maps a key to a HID usage (keyboard usage page). Used for the UHID keyboard, which the
    /// lock screen accepts where injected keycodes are ignored.
    /// </summary>
    public static bool TryMapToHid(Key key, out byte usage)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            usage = HidKeyboard.Usage.Letter((char)('a' + (key - Key.A)));
            return true;
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            usage = HidKeyboard.Usage.Digit(key - Key.D0);
            return true;
        }

        if (key is >= Key.F1 and <= Key.F12)
        {
            usage = HidKeyboard.Usage.Function(key - Key.F1 + 1);
            return true;
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            usage = HidKeyboard.Usage.Digit(key - Key.NumPad0);
            return true;
        }

        switch (key)
        {
            case Key.Enter: usage = HidKeyboard.Usage.Enter; return true;
            case Key.Back: usage = HidKeyboard.Usage.Backspace; return true;
            case Key.Tab: usage = HidKeyboard.Usage.Tab; return true;
            case Key.Escape: usage = HidKeyboard.Usage.Escape; return true;
            case Key.Space: usage = HidKeyboard.Usage.Space; return true;
            case Key.Left: usage = HidKeyboard.Usage.Left; return true;
            case Key.Right: usage = HidKeyboard.Usage.Right; return true;
            case Key.Up: usage = HidKeyboard.Usage.Up; return true;
            case Key.Down: usage = HidKeyboard.Usage.Down; return true;
            case Key.Home: usage = HidKeyboard.Usage.Home; return true;
            case Key.End: usage = HidKeyboard.Usage.End; return true;
            case Key.PageUp: usage = HidKeyboard.Usage.PageUp; return true;
            case Key.PageDown: usage = HidKeyboard.Usage.PageDown; return true;
            case Key.Insert: usage = HidKeyboard.Usage.Insert; return true;
            case Key.Delete: usage = HidKeyboard.Usage.Delete; return true;
            case Key.OemComma: usage = HidKeyboard.Usage.Comma; return true;
            case Key.OemPeriod: usage = HidKeyboard.Usage.Period; return true;
            case Key.OemMinus: usage = HidKeyboard.Usage.Minus; return true;
            case Key.OemPlus: usage = HidKeyboard.Usage.Equal; return true;
            case Key.OemSemicolon: usage = HidKeyboard.Usage.Semicolon; return true;
            case Key.OemQuotes: usage = HidKeyboard.Usage.Apostrophe; return true;
            case Key.OemOpenBrackets: usage = HidKeyboard.Usage.LeftBracket; return true;
            case Key.OemCloseBrackets: usage = HidKeyboard.Usage.RightBracket; return true;
            case Key.OemPipe: usage = HidKeyboard.Usage.Backslash; return true;
            case Key.OemTilde: usage = HidKeyboard.Usage.Grave; return true;
            case Key.OemQuestion: usage = HidKeyboard.Usage.Slash; return true;
            default:
                usage = HidKeyboard.Usage.None;
                return false;
        }
    }

    /// <summary>Translates Avalonia modifiers into the HID modifier byte.</summary>
    public static byte ToHidModifiers(KeyModifiers modifiers)
    {
        byte value = 0;

        if (modifiers.HasFlag(KeyModifiers.Control)) value |= HidKeyboard.ModifierLeftCtrl;
        if (modifiers.HasFlag(KeyModifiers.Shift)) value |= HidKeyboard.ModifierLeftShift;
        if (modifiers.HasFlag(KeyModifiers.Alt)) value |= HidKeyboard.ModifierLeftAlt;
        if (modifiers.HasFlag(KeyModifiers.Meta)) value |= HidKeyboard.ModifierLeftGui;

        return value;
    }

    public static bool TryMap(Key key, out int keycode)    {
        // Letters and digits are contiguous in both enums.
        if (key is >= Key.A and <= Key.Z)
        {
            keycode = AndroidKeycode.A + (key - Key.A);
            return true;
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            keycode = AndroidKeycode.Digit0 + (key - Key.D0);
            return true;
        }

        if (key is >= Key.F1 and <= Key.F12)
        {
            keycode = AndroidKeycode.F1 + (key - Key.F1);
            return true;
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            keycode = 144 + (key - Key.NumPad0); // KEYCODE_NUMPAD_0 .. KEYCODE_NUMPAD_9
            return true;
        }

        switch (key)
        {
            case Key.Enter: keycode = AndroidKeycode.Enter; return true;
            case Key.Back: keycode = AndroidKeycode.Backspace; return true;
            case Key.Tab: keycode = AndroidKeycode.Tab; return true;
            case Key.Escape: keycode = AndroidKeycode.Escape; return true;
            case Key.Space: keycode = AndroidKeycode.Space; return true;
            case Key.Left: keycode = AndroidKeycode.DpadLeft; return true;
            case Key.Right: keycode = AndroidKeycode.DpadRight; return true;
            case Key.Up: keycode = AndroidKeycode.DpadUp; return true;
            case Key.Down: keycode = AndroidKeycode.DpadDown; return true;
            case Key.Home: keycode = AndroidKeycode.MoveHome; return true;
            case Key.End: keycode = AndroidKeycode.MoveEnd; return true;
            case Key.PageUp: keycode = AndroidKeycode.PageUp; return true;
            case Key.PageDown: keycode = AndroidKeycode.PageDown; return true;
            case Key.Insert: keycode = AndroidKeycode.Insert; return true;
            case Key.Delete: keycode = AndroidKeycode.ForwardDelete; return true;
            case Key.OemComma: keycode = AndroidKeycode.Comma; return true;
            case Key.OemPeriod: keycode = AndroidKeycode.Period; return true;
            case Key.OemMinus: keycode = AndroidKeycode.Minus; return true;
            case Key.OemPlus: keycode = AndroidKeycode.EqualSign; return true;
            case Key.OemSemicolon: keycode = AndroidKeycode.Semicolon; return true;
            case Key.OemQuotes: keycode = AndroidKeycode.Apostrophe; return true;
            case Key.OemOpenBrackets: keycode = AndroidKeycode.LeftBracket; return true;
            case Key.OemCloseBrackets: keycode = AndroidKeycode.RightBracket; return true;
            case Key.OemPipe: keycode = AndroidKeycode.Backslash; return true;
            case Key.OemTilde: keycode = AndroidKeycode.Grave; return true;
            case Key.OemQuestion: keycode = AndroidKeycode.Slash; return true;
            default:
                keycode = 0;
                return false;
        }
    }
}
