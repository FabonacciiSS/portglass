using Portglass.Core.Settings;
using Xunit;

namespace Portglass.Core.Tests;

public class SettingsTests
{
    [Fact]
    public void Remembering_endpoint_dedupes_and_keeps_newest_first()
    {
        var settings = new PortglassSettings();

        settings.RememberEndpoint("192.0.2.10:5555");
        settings.RememberEndpoint("10.0.0.5:5555");
        settings.RememberEndpoint("192.0.2.10:5555");

        Assert.Equal(2, settings.KnownEndpoints.Count);
        Assert.Equal("192.0.2.10:5555", settings.KnownEndpoints[0]);
        Assert.Equal("10.0.0.5:5555", settings.KnownEndpoints[1]);
    }

    [Fact]
    public void Remembering_endpoint_is_case_insensitive()
    {
        var settings = new PortglassSettings();
        settings.RememberEndpoint("Phone.Local:5555");
        settings.RememberEndpoint("phone.local:5555");

        Assert.Single(settings.KnownEndpoints);
    }

    [Fact]
    public void Endpoint_list_is_capped()
    {
        var settings = new PortglassSettings();
        for (int i = 1; i <= 12; i++)
        {
            settings.RememberEndpoint($"10.0.0.{i}:5555");
        }

        Assert.Equal(8, settings.KnownEndpoints.Count);
        Assert.Equal("10.0.0.12:5555", settings.KnownEndpoints[0]);
    }

    [Fact]
    public void Wireless_preference_is_per_usb_serial()
    {
        var settings = new PortglassSettings();
        settings.RememberWirelessSerial("R5CN1234ABCD");
        settings.RememberWirelessSerial("host:5555");

        Assert.True(settings.PrefersWireless("ujn0220c17025910"));
        Assert.False(settings.PrefersWireless("OTHER"));
        Assert.Single(settings.WirelessSerials);
    }

    [Fact]
    public void Store_round_trips()
    {
        string path = Path.Combine(Path.GetTempPath(), $"portglass-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path);
            var settings = new PortglassSettings();
            settings.RememberEndpoint("192.0.2.10:5555");
            settings.RememberWirelessSerial("SERIAL1");
            settings.LastSerial = "SERIAL1";

            store.Save(settings);
            PortglassSettings loaded = store.Load();

            Assert.Equal(settings.KnownEndpoints, loaded.KnownEndpoints);
            Assert.Equal(settings.WirelessSerials, loaded.WirelessSerials);
            Assert.Equal("SERIAL1", loaded.LastSerial);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_or_corrupt_file_yields_defaults()
    {
        string path = Path.Combine(Path.GetTempPath(), $"portglass-missing-{Guid.NewGuid():N}.json");
        Assert.Empty(new SettingsStore(path).Load().KnownEndpoints);

        string corrupt = Path.Combine(Path.GetTempPath(), $"portglass-corrupt-{Guid.NewGuid():N}.json");
        File.WriteAllText(corrupt, "{ not json");
        try
        {
            Assert.Empty(new SettingsStore(corrupt).Load().KnownEndpoints);
        }
        finally
        {
            File.Delete(corrupt);
        }
    }
}
