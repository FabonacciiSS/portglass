using Portglass.Adb;
using Xunit;

namespace Portglass.Core.Tests;

public class DeviceGroupingTests
{
    private static AdbDevice Device(string serial, string model = "OCE_AN10", string state = "device")
        => new(serial, state, model);

    private static Dictionary<string, string> Physical(params (string Serial, string Physical)[] pairs)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string serial, string physical) in pairs)
        {
            map[serial] = physical;
        }

        return map;
    }

    [Fact]
    public void Merges_usb_and_wifi_into_one_row()
    {
        var devices = new[] { Device("R5CN1234ABCD"), Device("192.0.2.10:5555") };
        var physical = Physical(
            ("R5CN1234ABCD", "R5CN1234ABCD"),
            ("192.0.2.10:5555", "R5CN1234ABCD"));

        IReadOnlyList<DeviceGroup> groups = DeviceGrouping.Group(devices, physical);

        DeviceGroup group = Assert.Single(groups);
        Assert.Equal("无线 + USB", group.TransportLabel);
        Assert.Equal("192.0.2.10:5555", group.PreferredSerial);
        Assert.Equal("R5CN1234ABCD", group.Serial);
        Assert.Equal("R5CN1234ABCD · 无线 + USB", group.Detail);
        Assert.True(group.IsOnline);
    }

    [Fact]
    public void Prefers_wifi_over_usb()
    {
        var devices = new[] { Device("USB1"), Device("10.0.0.9:5555") };
        var physical = Physical(("USB1", "PHYS"), ("10.0.0.9:5555", "PHYS"));

        Assert.Equal("10.0.0.9:5555", DeviceGrouping.Group(devices, physical)[0].PreferredSerial);
    }

    [Fact]
    public void Falls_back_to_usb_when_wifi_is_offline()
    {
        var devices = new[] { Device("USB1"), Device("10.0.0.9:5555", state: "offline") };
        var physical = Physical(("USB1", "PHYS"), ("10.0.0.9:5555", "PHYS"));

        DeviceGroup group = DeviceGrouping.Group(devices, physical)[0];
        Assert.Equal("USB1", group.PreferredSerial);
        Assert.Equal("无线 + USB", group.TransportLabel);
    }

    [Fact]
    public void Single_usb_transport_is_labelled_usb()
    {
        var groups = DeviceGrouping.Group(
            new[] { Device("UJN1") },
            Physical(("UJN1", "UJN1")));

        Assert.Equal("USB", groups[0].TransportLabel);
        Assert.Equal("UJN1 · USB", groups[0].Detail);
    }

    [Fact]
    public void Single_wifi_transport_is_labelled_wireless()
    {
        var groups = DeviceGrouping.Group(
            new[] { Device("192.0.2.10:5555") },
            Physical(("192.0.2.10:5555", "UJN1")));

        Assert.Equal("无线", groups[0].TransportLabel);
        Assert.Equal("UJN1 · 无线", groups[0].Detail);
    }

    [Fact]
    public void Different_phones_stay_separate()
    {
        var devices = new[] { Device("PHONE_A"), Device("PHONE_B") };
        var physical = Physical(("PHONE_A", "PHONE_A"), ("PHONE_B", "PHONE_B"));

        Assert.Equal(2, DeviceGrouping.Group(devices, physical).Count);
    }

    [Fact]
    public void Unknown_physical_serial_falls_back_to_the_adb_serial()
    {
        var devices = new[] { Device("UJN1"), Device("192.0.2.11:5555") };

        IReadOnlyList<DeviceGroup> groups = DeviceGrouping.Group(devices, new Dictionary<string, string>());

        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void Rows_are_sorted_by_device_name()
    {
        var devices = new[] { Device("B", "Zeta"), Device("A", "Alpha") };
        var physical = Physical(("A", "A"), ("B", "B"));

        var names = DeviceGrouping.Group(devices, physical).Select(g => g.Name).ToArray();
        Assert.Equal(new[] { "Alpha", "Zeta" }, names);
    }

    [Fact]
    public void Drops_offline_wifi_transports_so_no_phantom_row_appears()
    {
        var devices = new[]
        {
            Device("SERIAL_A"),
            Device("192.0.2.10:5555"),
            Device("192.0.2.99:5555", state: "offline"),
            Device("SERIAL_B"),
        };

        IReadOnlyList<AdbDevice> alive = DeviceGrouping.WithoutDeadNetworkTransports(devices);
        var physical = Physical(
            ("SERIAL_A", "SERIAL_A"),
            ("192.0.2.10:5555", "SERIAL_A"),
            ("SERIAL_B", "SERIAL_B"));

        IReadOnlyList<DeviceGroup> groups = DeviceGrouping.Group(alive, physical);

        Assert.DoesNotContain(alive, d => d.Serial == "192.0.2.99:5555");
        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void Keeps_offline_usb_transports()
    {
        // An unauthorized or rebooting phone over USB still deserves a row, otherwise the
        // console would look empty while a cable is plugged in.
        var devices = new[] { Device("R5CN1234ABCD", state: "offline") };

        Assert.Single(DeviceGrouping.WithoutDeadNetworkTransports(devices));
    }
}
