using PortholeWin.Core.Protocol;
using Xunit;

namespace PortholeWin.Core.Tests;

public class ControlMessageWriterTests
{
    private static string Write(Action<ControlMessageWriter> send)
    {
        using var stream = new MemoryStream();
        var writer = new ControlMessageWriter(stream);
        send(writer);
        return Convert.ToHexString(stream.ToArray());
    }

    [Fact]
    public void Keycode_layout_matches_scrcpy_reader()
    {
        // type(1) action(1) keycode(4) repeat(4) metaState(4)
        string hex = Write(w => w.InjectKeycode(AndroidKeyAction.Down, AndroidKeycode.Back));

        Assert.Equal("0000000000040000000000000000", hex);
        Assert.Equal(14, hex.Length / 2);
    }

    [Fact]
    public void Keycode_carries_meta_state()
    {
        string hex = Write(w => w.InjectKeycode(
            AndroidKeyAction.Up, AndroidKeycode.A, repeat: 2,
            metaState: AndroidMetaState.ShiftLeft | AndroidMetaState.CtrlLeft));

        // meta = 0x0040 | 0x1000 = 0x00001040
        Assert.Equal("00010000001D0000000200001040", hex);
    }

    [Fact]
    public void Touch_layout_matches_scrcpy_reader()
    {
        // type(1) action(1) pointerId(8) x(4) y(4) w(2) h(2) pressure(2) actionButton(4) buttons(4)
        string hex = Write(w => w.InjectTouch(
            AndroidMotionAction.Down, x: 100, y: 200, screenWidth: 652, screenHeight: 1440));

        Assert.Equal(
            "02" + "00" + "FFFFFFFFFFFFFFFF" + "00000064" + "000000C8" +
            "028C" + "05A0" + "FFFF" + "00000000" + "00000001",
            hex);

        Assert.Equal(32, hex.Length / 2);
    }

    [Fact]
    public void Touch_up_uses_zero_pressure()
    {
        string hex = Write(w => w.InjectTouch(
            AndroidMotionAction.Up, 1, 2, 652, 1440, pressure: 0, buttons: AndroidButton.None));

        Assert.Contains("00000000" + "00000000", hex); // actionButton + buttons
        Assert.Contains("028C" + "05A0", hex);         // screen size
        Assert.Contains("0000" + "0000000000000000", hex); // zero pressure
    }

    [Fact]
    public void Scroll_layout_matches_scrcpy_reader()
    {
        // type(1) x(4) y(4) w(2) h(2) hScroll(2) vScroll(2) buttons(4)
        string hex = Write(w => w.InjectScroll(
            100, 200, 652, 1440, horizontal: 0, vertical: ControlMessageWriter.ScrollUnit));

        Assert.Equal(
            "03" + "00000064" + "000000C8" + "028C" + "05A0" + "0000" + "0800" + "00000000",
            hex);

        Assert.Equal(21, hex.Length / 2);
    }

    [Fact]
    public void Scroll_negative_unit_is_twos_complement()
    {
        string hex = Write(w => w.InjectScroll(0, 0, 652, 1440, 0, -ControlMessageWriter.ScrollUnit));
        Assert.Contains("F800", hex);
    }

    [Fact]
    public void Set_clipboard_layout()
    {
        // type(1) sequence(8) paste(1) length(4) text
        string hex = Write(w => w.SetClipboard(1, "hi", paste: true));

        Assert.Equal("09" + "0000000000000001" + "01" + "00000002" + "6869", hex);
    }

    [Fact]
    public void Set_clipboard_encodes_utf8()
    {
        string hex = Write(w => w.SetClipboard(2, "中", paste: false));
        Assert.EndsWith("E4B8AD", hex);
        Assert.Equal("0000000000000002" + "00" + "00000003", hex.Substring(2, 26));
    }

    [Fact]
    public void Inject_text_layout()
    {
        string hex = Write(w => w.InjectText("ab"));
        Assert.Equal("01" + "00000002" + "6162", hex);
    }

    [Fact]
    public void Empty_commands_are_a_single_byte()
    {
        Assert.Equal("0B", Write(w => w.RotateDevice()));
        Assert.Equal("05", Write(w => w.ExpandNotificationPanel()));
        Assert.Equal("06", Write(w => w.ExpandSettingsPanel()));
        Assert.Equal("07", Write(w => w.CollapsePanels()));
    }

    [Fact]
    public void Back_or_screen_on_is_two_bytes()
    {
        Assert.Equal("0400", Write(w => w.BackOrScreenOn(AndroidKeyAction.Down)));
        Assert.Equal("0401", Write(w => w.BackOrScreenOn(AndroidKeyAction.Up)));
    }

    [Fact]
    public void Display_power_is_two_bytes()
    {
        Assert.Equal("0A00", Write(w => w.SetDisplayPower(false)));
        Assert.Equal("0A01", Write(w => w.SetDisplayPower(true)));
    }

    [Fact]
    public void Get_clipboard_is_two_bytes()
    {
        Assert.Equal("0800", Write(w => w.GetClipboard()));
        Assert.Equal("0801", Write(w => w.GetClipboard(1)));
    }
}

public class AndroidKeycodeTests
{
    [Theory]
    [InlineData("back", 4)]
    [InlineData("home", 3)]
    [InlineData("enter", 66)]
    [InlineData("app_switch", 187)]
    [InlineData("a", 29)]
    [InlineData("Z", 54)]
    [InlineData("0", 7)]
    [InlineData("9", 16)]
    public void Parses_names_and_characters(string name, int expected)
    {
        Assert.True(AndroidKeycode.TryParse(name, out int keycode));
        Assert.Equal(expected, keycode);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("ab")]
    [InlineData("")]
    public void Rejects_unknown_names(string name)
    {
        Assert.False(AndroidKeycode.TryParse(name, out _));
    }
}
