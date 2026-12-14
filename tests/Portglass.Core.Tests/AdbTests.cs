using Portglass.Adb;
using Portglass.Core.Protocol;
using Xunit;

namespace Portglass.Core.Tests;

public class AdbParsingTests
{
    // Real output from a HUAWEI Mate 40 Pro on Windows.
    private const string DevicesOutput = """
        List of devices attached
        R5CN1234ABCD       device product:OCE-AN10 model:OCE_AN10 device:HWOCE-L transport_id:3
        192.0.2.10:5555       offline transport_id:7
        unauthorized123        unauthorized

        """;

    [Fact]
    public void Parses_usb_device_with_properties()
    {
        var devices = AdbClient.ParseDevices(DevicesOutput);

        Assert.Equal(3, devices.Count);

        var usb = devices[0];
        Assert.Equal("R5CN1234ABCD", usb.Serial);
        Assert.Equal("device", usb.State);
        Assert.Equal("OCE_AN10", usb.Model);
        Assert.Equal("OCE-AN10", usb.Product);
        Assert.Equal("HWOCE-L", usb.Device);
        Assert.Equal(3, usb.TransportId);
        Assert.True(usb.IsOnline);
        Assert.Equal("OCE_AN10", usb.DisplayName);
    }

    [Fact]
    public void Parses_network_and_unauthorized_devices()
    {
        var devices = AdbClient.ParseDevices(DevicesOutput);

        Assert.Equal("192.0.2.10:5555", devices[1].Serial);
        Assert.False(devices[1].IsOnline);
        Assert.Equal("192.0.2.10:5555", devices[1].DisplayName);

        Assert.Equal("unauthorized", devices[2].State);
        Assert.False(devices[2].IsOnline);
    }

    [Fact]
    public void Ignores_header_and_blank_lines()
    {
        Assert.Empty(AdbClient.ParseDevices("List of devices attached\n\n"));
        Assert.Empty(AdbClient.ParseDevices(string.Empty));
    }

    [Fact]
    public void Parses_wifi_ip_from_ip_addr_output()
    {
        const string output = """
               4: wlan0: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500 qdisc mq state UP
                   inet 192.0.2.10/24 brd 192.0.2.1055 scope global wlan0
                   valid_lft forever preferred_lft forever
            """;

        Assert.Equal("192.0.2.10", AdbClient.ParseWifiIp(output));
    }

    [Fact]
    public void Parses_first_ipv4_when_several_addresses_exist()
    {
        const string output = """
                   inet 10.0.0.7/24 brd 10.0.0.255 scope global wlan0
                   inet 192.0.2.10/24 brd 192.0.2.1055 scope global secondary wlan0
            """;

        Assert.Equal("10.0.0.7", AdbClient.ParseWifiIp(output));
    }

    [Fact]
    public void Returns_null_when_wifi_is_down()
    {
        Assert.Null(AdbClient.ParseWifiIp("Device wlan0 does not exist"));
        Assert.Null(AdbClient.ParseWifiIp(string.Empty));
    }

    [Fact]
    public void Parses_connected_ssid_from_cmd_wifi_status()
    {
        const string output = """
            Wifi is enabled
            Wifi scanning is always available

            ==== Primary ClientModeManager instance ====
            Wifi is connected to "XB_ME_Meeting_5G"
            WifiInfo: SSID: "XB_ME_Meeting_5G", BSSID: 10:7c:61:7e:1c:54, MAC: 0e:6f:ad:84:d0:5b, IP: /192.0.2.87
            """;

        Assert.Equal("XB_ME_Meeting_5G", AdbClient.ParseWifiSsid(output));
    }

    [Fact]
    public void Returns_null_ssid_when_no_wifiinfo_line_exists()
    {
        Assert.Null(AdbClient.ParseWifiSsid("Wifi is enabled\nWifi scanning is always available"));
        Assert.Null(AdbClient.ParseWifiSsid(string.Empty));
    }

    [Fact]
    public void Builds_cmd_wifi_join_with_quoted_values()
    {
        string command = AdbClient.BuildJoinWifiCommand("Hotspot 1234", "s3cret!pass");

        Assert.Equal(
            "cmd wifi connect-network 'Hotspot 1234' wpa2 's3cret!pass' -r none",
            command);
    }

    [Fact]
    public void Escapes_single_quotes_in_hotspot_credentials()
    {
        string command = AdbClient.BuildJoinWifiCommand("my'ssid", "a'b");

        Assert.Contains(@"'my'\''ssid'", command);
        Assert.Contains(@"'a'\''b'", command);
    }

    [Fact]
    public void Parses_recent_files_from_find_output()
    {
        const string output = """
            1793239794.0|4010647|/sdcard/Movies/screen-20261214-134941.mp4
            1792673532.0|45492663|/sdcard/DCIM/Camera/IMG_20261209.jpg
            not-a-line
            """;

        IReadOnlyList<RecentFile> files = AdbClient.ParseRecentFiles(output);

        Assert.Equal(2, files.Count);
        Assert.Equal("screen-20261214-134941.mp4", files[0].Name);
        Assert.Equal(4010647, files[0].SizeBytes);
        Assert.Equal("/sdcard/DCIM/Camera/IMG_20261209.jpg", files[1].Path);
    }

    [Fact]
    public void Skips_hidden_bookkeeping_files()
    {
        const string output = """
            1793239900.0|1024|/sdcard/Download/.escheck.tmp
            1793239794.0|4010647|/sdcard/Movies/screen-20261214-134941.mp4
            """;

        IReadOnlyList<RecentFile> files = AdbClient.ParseRecentFiles(output);

        RecentFile file = Assert.Single(files);
        Assert.Equal("screen-20261214-134941.mp4", file.Name);
    }

    [Fact]
    public void Skips_recent_file_lines_without_absolute_path()
    {
        Assert.Empty(AdbClient.ParseRecentFiles("1793239794.0|4010647|relative.mp4"));
        Assert.Empty(AdbClient.ParseRecentFiles(string.Empty));
    }
}

public class ScrcpyServerOptionsTests
{
    [Fact]
    public void Builds_command_with_documented_option_names()
    {
        var options = new ScrcpyServerOptions
        {
            Scid = "5f718a01",
            MaxSize = 1440,
            VideoBitRate = 8_000_000,
            MaxFps = 45,
        };

        string command = options.BuildServerCommand();

        Assert.Contains("com.genymobile.scrcpy.Server 5.0.1", command);
        Assert.Contains("scid=5f718a01", command);
        Assert.Contains("video_bit_rate=8000000", command);
        Assert.Contains("max_size=1440", command);
        Assert.Contains("max_fps=45", command);
        Assert.Contains("audio=false", command);
        Assert.Contains("stay_awake=true", command);
        Assert.StartsWith("CLASSPATH=/data/local/tmp/scrcpy-server.jar app_process /", command);

        // The pre-2.x name is silently ignored by the server, so it must never appear.
        Assert.DoesNotContain(" bit_rate=", command);
    }

    [Fact]
    public void Socket_name_is_derived_from_scid()
    {
        var options = new ScrcpyServerOptions { Scid = "5f718a01" };
        Assert.Equal("scrcpy_5f718a01", options.SocketName);
    }

    [Fact]
    public void Default_scid_is_valid_for_the_device_side_parser()
    {
        var options = new ScrcpyServerOptions();

        Assert.True(Scid.TryParse(options.Scid, out int value));
        Assert.InRange(value, 1, Scid.MaxValue);
        Assert.Contains($"scid={options.Scid}", options.BuildServerCommand());
    }

    [Fact]
    public void Stay_awake_can_be_disabled()
    {
        var options = new ScrcpyServerOptions { StayAwake = false };
        Assert.Contains("stay_awake=false", options.BuildServerCommand());
    }
}
