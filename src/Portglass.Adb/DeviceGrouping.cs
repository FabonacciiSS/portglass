namespace Portglass.Adb;

/// <summary>One physical phone, possibly reachable over several adb transports.</summary>
public sealed record DeviceGroup(
    string Name,
    string Serial,
    string TransportLabel,
    string PreferredSerial,
    bool IsOnline)
{
    /// <summary>Second line of the console row, e.g. <c>R5CN1234ABCD · 无线</c>.</summary>
    public string Detail => $"{Serial} · {TransportLabel}";

    public string StateText => IsOnline ? "已连接" : "离线";
}

public static class DeviceGrouping
{
    /// <summary>
    /// Drops Wi-Fi transports that went away. They stay in <c>adb devices</c> as "offline" and can
    /// no longer report their hardware serial, so each one would show up as an extra phantom
    /// phone next to the real one. They are useless anyway: opening one fails.
    /// </summary>
    public static IReadOnlyList<AdbDevice> WithoutDeadNetworkTransports(IReadOnlyList<AdbDevice> devices)
        => devices.Where(d => d.IsOnline || !d.Serial.Contains(':')).ToList();

    /// <summary>
    /// Collapses transports into devices. A phone with the cable in and Wi-Fi on appears twice
    /// in <c>adb devices</c>; the hardware serial is what identifies it as one device, so the
    /// console shows one row per phone instead of two confusing ones.
    /// </summary>
    /// <param name="physicalSerials">adb serial → hardware serial, or null when unknown.</param>
    public static IReadOnlyList<DeviceGroup> Group(
        IReadOnlyList<AdbDevice> devices,
        IReadOnlyDictionary<string, string> physicalSerials)
    {
        string Identity(AdbDevice device)
            => physicalSerials.TryGetValue(device.Serial, out string? physical) && !string.IsNullOrWhiteSpace(physical)
                ? physical
                : device.Serial;

        var groups = new List<DeviceGroup>();

        foreach (IGrouping<string, AdbDevice> group in devices.GroupBy(Identity, StringComparer.OrdinalIgnoreCase))
        {
            AdbDevice[] transports = group.ToArray();

            // Prefer Wi-Fi when both are available: it is the transport the user configured on
            // purpose, and the cable is usually only charging.
            AdbDevice preferred =
                transports.FirstOrDefault(d => d.IsOnline && d.Serial.Contains(':'))
                ?? transports.FirstOrDefault(d => d.IsOnline)
                ?? transports[0];

            string label = transports.Length > 1
                ? "无线 + USB"
                : preferred.Serial.Contains(':') ? "无线" : "USB";

            groups.Add(new DeviceGroup(
                preferred.DisplayName,
                group.Key,
                label,
                preferred.Serial,
                transports.Any(t => t.IsOnline)));
        }

        return groups
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
