using System.Text.Json;
using System.Text.Json.Serialization;

namespace Portglass.Core.Settings;

/// <summary>
/// Small persisted state: which wireless endpoints we have used, and which phones were
/// switched to wireless at least once.
/// </summary>
/// <remarks>
/// <c>adb tcpip</c> is not persistent on the device - a reboot puts adbd back into USB mode -
/// so "prefers wireless" is used to re-provision the phone automatically the next time it is
/// plugged in, rather than pretending the wireless endpoint survives a reboot.
/// </remarks>
public sealed class PortglassSettings
{
    [JsonPropertyName("knownEndpoints")]
    public List<string> KnownEndpoints { get; set; } = [];

    [JsonPropertyName("wirelessSerials")]
    public List<string> WirelessSerials { get; set; } = [];

    [JsonPropertyName("lastSerial")]
    public string? LastSerial { get; set; }

    /// <summary>Window geometry per device serial, restored next time it is opened.</summary>
    [JsonPropertyName("placements")]
    public Dictionary<string, WindowPlacement> Placements { get; set; } = [];

    public void RememberPlacement(string serial, WindowPlacement placement)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return;
        }

        Placements[serial] = placement;
    }

    public WindowPlacement? GetPlacement(string? serial)
        => serial is not null && Placements.TryGetValue(serial, out WindowPlacement? placement)
            ? placement
            : null;

    public void RememberEndpoint(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return;
        }

        string normalized = endpoint.Trim();
        KnownEndpoints.RemoveAll(e => string.Equals(e, normalized, StringComparison.OrdinalIgnoreCase));
        KnownEndpoints.Insert(0, normalized);

        const int max = 8;
        if (KnownEndpoints.Count > max)
        {
            KnownEndpoints.RemoveRange(max, KnownEndpoints.Count - max);
        }
    }

    public void ForgetEndpoint(string endpoint)
        => KnownEndpoints.RemoveAll(e => string.Equals(e, endpoint, StringComparison.OrdinalIgnoreCase));

    public void RememberWirelessSerial(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial) || serial.Contains(':'))
        {
            return;
        }

        if (!WirelessSerials.Contains(serial, StringComparer.OrdinalIgnoreCase))
        {
            WirelessSerials.Add(serial);
        }
    }

    public bool PrefersWireless(string serial)
        => WirelessSerials.Contains(serial, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Saved window geometry for one device.</summary>
public sealed class WindowPlacement
{
    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }

    [JsonPropertyName("width")]
    public double Width { get; set; }

    [JsonPropertyName("height")]
    public double Height { get; set; }
}

/// <summary>Loads/saves <see cref="PortglassSettings"/> as JSON. Never throws on load.</summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
    };

    public string Path { get; } = path;

    public static string DefaultPath { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Portglass",
        "settings.json");

    public PortglassSettings Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return new PortglassSettings();
            }

            string json = File.ReadAllText(Path);
            return JsonSerializer.Deserialize<PortglassSettings>(json, Options) ?? new PortglassSettings();
        }
        catch
        {
            // A corrupt settings file must never stop the app from starting.
            return new PortglassSettings();
        }
    }

    public void Save(PortglassSettings settings)
    {
        try
        {
            string? directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(Path, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // Settings are a convenience; failing to persist them is not fatal.
        }
    }
}
