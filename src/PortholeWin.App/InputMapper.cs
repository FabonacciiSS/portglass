using Avalonia.Input;
using PortholeWin.Core.Protocol;

namespace PortholeWin.App;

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

    public static bool TryMap(Key key, out int keycode)
    {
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
