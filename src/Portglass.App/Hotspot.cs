using System.Diagnostics;
using System.Text;

namespace Portglass.App;

/// <summary>
/// Turns the PC into a Wi-Fi access point for the cross-network fallback.
///
/// Windows exposes tethering through WinRT only. The app targets plain <c>net8.0</c> (no
/// Windows SDK projection, which would add tens of megabytes to the single-file build), so
/// the handful of calls go through a short PowerShell snippet. It costs about a second,
/// which is irrelevant next to starting a hotspot and moving a phone onto it.
/// </summary>
internal static class Hotspot
{
    private const string Prelude = """
        $ErrorActionPreference = 'Stop'
        [void][Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager,Windows.Networking.NetworkOperators,ContentType=WindowsRuntime]
        $profile = [Windows.Networking.Connectivity.NetworkInformation]::GetInternetConnectionProfile()
        $manager = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager]::CreateFromConnectionProfile($profile)
        """;

    private const string StartScript = Prelude + """

        $null = $manager.StartTetheringAsync()
        for ($i = 0; $i -lt 60; $i++) {
            Start-Sleep -Milliseconds 250
            if ($manager.TetheringOperationalState.ToString() -eq 'On') { break }
        }
        if ($manager.TetheringOperationalState.ToString() -ne 'On') { 'state=Failed'; exit 1 }
        $config = $manager.GetCurrentAccessPointConfiguration()
        'state=On'
        "ssid=$($config.Ssid)"
        "pass=$($config.Passphrase)"
        """;

    private static readonly string StopScript = Prelude + """

        $null = $manager.StopTetheringAsync()
        for ($i = 0; $i -lt 40; $i++) {
            Start-Sleep -Milliseconds 250
            if ($manager.TetheringOperationalState.ToString() -eq 'Off') { break }
        }
        'state=' + $manager.TetheringOperationalState.ToString()
        """;

    /// <summary>Starts the hotspot and returns its credentials, or null when it cannot start.</summary>
    public static async Task<HotspotInfo?> StartAsync(CancellationToken cancellationToken = default)
    {
        Dictionary<string, string> values = await RunAsync(StartScript, cancellationToken).ConfigureAwait(false);
        if (!values.TryGetValue("state", out string? state) || state != "On")
        {
            return null;
        }

        if (!values.TryGetValue("ssid", out string? ssid) || string.IsNullOrWhiteSpace(ssid))
        {
            return null;
        }

        // A crash or a kill still has to give the PC its network back.
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        values.TryGetValue("pass", out string? passphrase);
        return new HotspotInfo(ssid, passphrase ?? string.Empty);
    }

    private static void OnProcessExit(object? sender, EventArgs e)
    {
        try
        {
            Task.Run(() => StopAsync()).Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // exit path: nothing useful left to do
        }
    }

    /// <summary>Stops the hotspot. Turning it off is also what sends the phone back to its own network.</summary>
    public static async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync(StopScript, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Dictionary<string, string>> RunAsync(string script, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script })
        {
            psi.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                return values;
            }

            Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            foreach (string line in (await stdout.ConfigureAwait(false)).Split('\n'))
            {
                int split = line.IndexOf('=');
                if (split > 0)
                {
                    values[line[..split].Trim()] = line[(split + 1)..].Trim();
                }
            }

            if (!values.ContainsKey("state"))
            {
                string error = (await stderr.ConfigureAwait(false)).Trim();
                if (error.Length > 0)
                {
                    AppLog.Warn($"hotspot: {error.Split('\n')[0].Trim()}");
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("hotspot", ex);
        }

        return values;
    }
}

internal sealed record HotspotInfo(string Ssid, string Passphrase);
