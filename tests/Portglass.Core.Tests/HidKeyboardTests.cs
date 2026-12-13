using System.Text;
using PortholeWin = Portglass.Core.Protocol;
using Xunit;

namespace Portglass.Core.Tests;

public class HidKeyboardTests
{
    [Theory]
    [InlineData(1, 0x1E)]
    [InlineData(5, 0x22)]
    [InlineData(9, 0x26)]
    [InlineData(0, 0x27)]
    public void Digits_map_to_the_standard_usages(int digit, byte expected)
        => Assert.Equal(expected, PortholeWin.HidKeyboard.Usage.Digit(digit));

    [Theory]
    [InlineData('a', 0x04)]
    [InlineData('z', 0x1D)]
    [InlineData('M', 0x10)]
    public void Letters_map_case_insensitively(char letter, byte expected)
        => Assert.Equal(expected, PortholeWin.HidKeyboard.Usage.Letter(letter));

    [Fact]
    public void Function_keys_start_at_0x3a()
    {
        Assert.Equal(0x3A, PortholeWin.HidKeyboard.Usage.Function(1));
        Assert.Equal(0x45, PortholeWin.HidKeyboard.Usage.Function(12));
        Assert.Equal(0x00, PortholeWin.HidKeyboard.Usage.Function(13));
    }

    [Fact]
    public void Report_descriptor_is_a_keyboard()
    {
        ReadOnlySpan<byte> descriptor = PortholeWin.HidKeyboard.ReportDescriptor;

        Assert.True(descriptor.Length > 40);
        Assert.Equal(0x05, descriptor[0]); // Usage Page
        Assert.Equal(0x01, descriptor[1]); // Generic Desktop
        Assert.Equal(0xC0, descriptor[^1]); // End Collection
    }

    [Fact]
    public void Report_puts_modifiers_first_and_key_in_the_first_slot()
    {
        Span<byte> report = stackalloc byte[PortholeWin.HidKeyboard.ReportSize];

        PortholeWin.HidKeyboard.WriteReport(report, PortholeWin.HidKeyboard.ModifierLeftShift, PortholeWin.HidKeyboard.Usage.Digit(1));

        Assert.Equal(PortholeWin.HidKeyboard.ModifierLeftShift, report[0]);
        Assert.Equal(0x00, report[1]);
        Assert.Equal(0x1E, report[2]);
        Assert.Equal(0x00, report[3]);
    }

    [Fact]
    public void Empty_report_releases_every_key()
    {
        Span<byte> report = stackalloc byte[PortholeWin.HidKeyboard.ReportSize];
        report.Fill(0xFF);

        PortholeWin.HidKeyboard.WriteReport(report, 0, PortholeWin.HidKeyboard.Usage.None);

        Assert.All(report.ToArray(), b => Assert.Equal(0x00, b));
    }
}

public class UhidMessageTests
{
    private static string Write(Action<PortholeWin.ControlMessageWriter> send)
    {
        using var stream = new MemoryStream();
        send(new PortholeWin.ControlMessageWriter(stream));
        return Convert.ToHexString(stream.ToArray());
    }

    [Fact]
    public void Uhid_create_layout_matches_scrcpy_reader()
    {
        byte[] descriptor = [0x05, 0x01, 0xC0];
        string hex = Write(w => w.UhidCreate(1, 0x1D6B, 0x0104, "ab", descriptor));

        // type(1) id(2) vendor(2) product(2) nameLen(1) name descLen(2) descriptor
        string expected =
            "0C" + "0001" + "1D6B" + "0104" + "02" + Encoding.UTF8.GetBytes("ab").Aggregate("", (s, b) => s + b.ToString("X2")) +
            "0003" + "0501C0";

        Assert.Equal(expected, hex);
    }

    [Fact]
    public void Uhid_input_layout_matches_scrcpy_reader()
    {
        string hex = Write(w => w.UhidInput(1, [0x02, 0x00, 0x1E, 0, 0, 0, 0, 0]));

        Assert.Equal("0D" + "0001" + "0008" + "02001E0000000000", hex);
    }

    [Fact]
    public void Uhid_destroy_is_three_bytes()
    {
        Assert.Equal("0E0001", Write(w => w.UhidDestroy(1)));
    }
}
