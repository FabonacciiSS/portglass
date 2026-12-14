using System.Diagnostics;
using System.Text;

namespace Portglass.Adb;

public sealed record AdbDevice(
    string Serial,
    string State,
    string? Model = null,
    string? Product = null,
    string? Device = null,
    int? TransportId = null)
{
    public bool IsOnline => State == "device";

    public string DisplayName =>
        !string.IsNullOrEmpty(Model) ? Model! : Serial;
}

public sealed record AdbResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Success => ExitCode == 0;

    public string Combined => string.IsNullOrEmpty(StdErr) ? StdOut : $"{StdOut}{StdErr}";

    public void EnsureSuccess(string what)
    {
        if (!Success)
        {
            throw new AdbException($"{what} failed (exit {ExitCode}): {Combined.Trim()}");
        }
    }
}

public sealed class AdbException(string message) : Exception(message);

/// <summary>
/// Thin wrapper around the adb binary. Everything goes through <see cref="ProcessStartInfo.ArgumentList"/>
/// so paths with spaces never need manual quoting.
/// </summary>
public sealed class AdbClient(string adbPath)
{
    public string AdbPath { get; } = Path.GetFullPath(adbPath);

    public static string? LocateAdb()
    {
        string? env = Environment.GetEnvironmentVariable("PORTGLASS_ADB");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
        {
            return Path.GetFullPath(env);
        }

        // Development tree first, then the runtime unpacked from the single-file build.
        string? bundled = Portglass.Core.RuntimeAssets.Find("adb.exe");
        if (bundled is not null)
        {
            return bundled;
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (path != null)
        {
            foreach (string folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(folder.Trim(), "adb.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    public async Task<AdbResult> RunAsync(
        IEnumerable<string> arguments,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(AdbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (string argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new AdbException($"failed to start {AdbPath}");
        }

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeoutCts = timeout is null ? null : new CancellationTokenSource(timeout.Value);
        using var linked = timeoutCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        return new AdbResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<AdbDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(["devices", "-l"], cancellationToken, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        result.EnsureSuccess("adb devices");
        return ParseDevices(result.StdOut);
    }

    /// <summary>Parses the output of <c>adb devices -l</c>.</summary>
    public static IReadOnlyList<AdbDevice> ParseDevices(string output)
    {
        var devices = new List<AdbDevice>();

        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*'))
            {
                continue;
            }

            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            string serial = parts[0];
            string state = parts[1];

            string? model = null, product = null, device = null;
            int? transportId = null;

            for (int i = 2; i < parts.Length; i++)
            {
                int colon = parts[i].IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }

                string key = parts[i][..colon];
                string value = parts[i][(colon + 1)..];

                switch (key)
                {
                    case "model": model = value; break;
                    case "product": product = value; break;
                    case "device": device = value; break;
                    case "transport_id" when int.TryParse(value, out int id): transportId = id; break;
                }
            }

            devices.Add(new AdbDevice(serial, state, model, product, device, transportId));
        }

        return devices;
    }

    public async Task PushAsync(string serial, string localPath, string remotePath, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(
            ["-s", serial, "push", localPath, remotePath],
            cancellationToken,
            TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        result.EnsureSuccess($"adb push {Path.GetFileName(localPath)}");
    }

    public async Task AddReverseAsync(string serial, string socketName, int localPort, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(
            ["-s", serial, "reverse", $"localabstract:{socketName}", $"tcp:{localPort}"],
            cancellationToken,
            TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        result.EnsureSuccess("adb reverse");
    }

    public async Task RemoveReverseAsync(string serial, string socketName, CancellationToken cancellationToken = default)
    {
        await RunAsync(
            ["-s", serial, "reverse", "--remove", $"localabstract:{socketName}"],
            cancellationToken,
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts <c>adb shell &lt;command&gt;</c> and keeps the process alive: its lifetime is tied to
    /// the scrcpy server running on the device.
    /// </summary>
    public Process StartShell(string serial, string command)
    {
        var psi = new ProcessStartInfo(AdbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(serial);
        psi.ArgumentList.Add("shell");
        psi.ArgumentList.Add(command);

        var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new AdbException("failed to start adb shell");
        }

        return process;
    }

    public async Task KillServerAsync(string serial, string scid, CancellationToken cancellationToken = default)
    {
        // Only ever target our own scid: "pkill -f scrcpy" would kill other sessions.
        await RunAsync(
            ["-s", serial, "shell", "pkill", "-f", $"scid={scid}"],
            cancellationToken,
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the device's hardware serial, which is identical whether it is reached over USB
    /// or over Wi-Fi - that is what lets the console show one row per phone instead of one
    /// per adb transport.
    /// </summary>
    public async Task<string?> GetPhysicalSerialAsync(string serial, CancellationToken cancellationToken = default)
    {
        foreach (string property in new[] { "ro.serialno", "ro.boot.serialno" })
        {
            try
            {
                var result = await RunAsync(
                    ["-s", serial, "shell", "getprop", property],
                    cancellationToken,
                    TimeSpan.FromSeconds(10)).ConfigureAwait(false);

                string value = result.StdOut.Trim();
                if (result.Success && value.Length > 0)
                {
                    return value;
                }
            }
            catch
            {
                // try the next property
            }
        }

        return null;
    }

    /// <summary>Turns the screen on (KEYCODE_WAKEUP). Harmless when it is already awake.</summary>
    public async Task WakeUpAsync(string serial, CancellationToken cancellationToken = default)
    {
        await RunAsync(
            ["-s", serial, "shell", "input", "keyevent", "224"],
            cancellationToken,
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }

    /// <summary>
    /// True when a (usually secure) keyguard is showing. Android refuses to inject input on a
    /// secure lock screen, so this is only used to explain the situation to the user.
    /// </summary>
    public async Task<bool> IsLockedAsync(string serial, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await RunAsync(
                ["-s", serial, "shell", "dumpsys", "window"],
                cancellationToken,
                TimeSpan.FromSeconds(10)).ConfigureAwait(false);

            if (!result.Success)
            {
                return false;
            }

            foreach (string line in result.StdOut.Split('\n'))
            {
                if (line.Contains("mDreamingLockscreen", StringComparison.Ordinal))
                {
                    return line.Contains("=true", StringComparison.Ordinal);
                }
            }
        }
        catch
        {
            // never let a diagnostic break the session
        }

        return false;
    }

    /// <summary>Reads the device's Wi-Fi IPv4 address, or <c>null</c> when it is not on Wi-Fi.</summary>
    public async Task<string?> GetWifiIpAsync(string serial, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(
            ["-s", serial, "shell", "ip", "-4", "addr", "show", "wlan0"],
            cancellationToken,
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        return result.Success ? ParseWifiIp(result.StdOut) : null;
    }

    /// <summary>Parses the first <c>inet</c> address out of <c>ip addr</c> output.</summary>
    public static string? ParseWifiIp(string output)
    {
        foreach (string line in output.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("inet ", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && System.Net.IPAddress.TryParse(parts[1].Split('/')[0], out var address))
            {
                return address.ToString();
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the SSID the phone is associated with, or <c>null</c> when it is not on Wi-Fi.
    /// Useful because "different network" is almost always "different SSID".
    /// </summary>
    public async Task<string?> GetWifiSsidAsync(string serial, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(
            ["-s", serial, "shell", "cmd", "wifi", "status"],
            cancellationToken,
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        return result.Success ? ParseWifiSsid(result.StdOut) : null;
    }

    /// <summary>Parses the connected SSID out of <c>cmd wifi status</c> output.</summary>
    public static string? ParseWifiSsid(string output)
    {
        foreach (string line in output.Split('\n'))
        {
            int marker = line.IndexOf("SSID: \"", StringComparison.Ordinal);
            if (marker < 0)
            {
                continue;
            }

            int start = marker + 7;
            int end = line.IndexOf('"', start);
            if (end > start)
            {
                return line[start..end];
            }
        }

        return null;
    }

    /// <summary>
    /// Makes the phone join a Wi-Fi network. Used by the hotspot fallback, where the PC is the
    /// access point and the phone has to move onto it.
    /// </summary>
    public async Task<bool> JoinWifiAsync(
        string serial,
        string ssid,
        string passphrase,
        CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(
            ["-s", serial, "shell", BuildJoinWifiCommand(ssid, passphrase)],
            cancellationToken,
            TimeSpan.FromSeconds(30)).ConfigureAwait(false);

        return result.Success
            && !result.Combined.Contains("Failed", StringComparison.OrdinalIgnoreCase)
            && !result.Combined.Contains("error", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds the <c>cmd wifi</c> call. Both values are single-quoted for the device shell so a
    /// passphrase containing <c>$</c> or <c>!</c> survives intact.
    /// </summary>
    public static string BuildJoinWifiCommand(string ssid, string passphrase)
        => $"cmd wifi connect-network {Quote(ssid)} wpa2 {Quote(passphrase)} -r none";

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    /// <summary>
    /// Lists the newest files on the phone (screen recordings, photos, downloads). Used by the
    /// "pull a file" picker, because Android refuses to hand a copied file to the clipboard sync.
    /// </summary>
    public async Task<IReadOnlyList<RecentFile>> ListRecentFilesAsync(
        string serial,
        int limit = 40,
        CancellationToken cancellationToken = default)
    {
        // toybox find supports -printf on Android 11+, so mtime/size/path come out already
        // separated; sorting happens on the device to keep the transfer small.
        string script =
            "find /sdcard/Movies /sdcard/DCIM /sdcard/Pictures /sdcard/Download " +
            $"-maxdepth 2 -type f -printf '%T@|%s|%p\\n' 2>/dev/null | sort -rn | head -n {limit}";

        var result = await RunAsync(
            ["-s", serial, "shell", script],
            cancellationToken,
            TimeSpan.FromSeconds(30)).ConfigureAwait(false);

        return result.Success ? ParseRecentFiles(result.StdOut) : Array.Empty<RecentFile>();
    }

    /// <summary>Parses <c>find -printf '%T@|%s|%p'</c> lines.</summary>
    public static IReadOnlyList<RecentFile> ParseRecentFiles(string output)
    {
        var files = new List<RecentFile>();

        foreach (string line in output.Split('\n'))
        {
            string[] parts = line.Trim().Split('|', 3);
            if (parts.Length != 3 || !parts[2].StartsWith('/'))
            {
                continue;
            }

            // Hidden files are Android's own bookkeeping (.escheck.tmp, .turing.dat) and are
            // never what someone wants to pull.
            if (System.IO.Path.GetFileName(parts[2]).StartsWith(".", StringComparison.Ordinal))
            {
                continue;
            }

            if (!double.TryParse(
                    parts[0],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double seconds))
            {
                continue;
            }

            if (!long.TryParse(parts[1], out long size))
            {
                continue;
            }

            files.Add(new RecentFile(
                parts[2],
                size,
                DateTimeOffset.FromUnixTimeSeconds((long)seconds).ToLocalTime()));
        }

        return files;
    }

    /// <summary>Copies a file off the phone.</summary>
    public async Task<bool> PullFileAsync(
        string serial,
        string remotePath,
        string localPath,
        CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(
            ["-s", serial, "pull", remotePath, localPath],
            cancellationToken,
            TimeSpan.FromMinutes(20)).ConfigureAwait(false);

        return result.Success && File.Exists(localPath);
    }

    /// <summary>Restarts adbd in TCP mode on the device (requires an authorized USB connection).</summary>
    public async Task EnableTcpipAsync(string serial, int port = 5555, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(
            ["-s", serial, "tcpip", port.ToString()],
            cancellationToken,
            TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        result.EnsureSuccess("adb tcpip");
    }

    /// <summary>
    /// Connects to a device over TCP. Returns true on success.
    /// Windows only gives up on an unreachable host after ~21 s, so the timeout has to be
    /// longer than that; otherwise every attempt to a phone on another network is cancelled
    /// before adb can report the failure.
    /// </summary>
    public async Task<bool> ConnectAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        AdbResult result;
        try
        {
            result = await RunAsync(
                ["connect", endpoint],
                cancellationToken,
                TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        return result.Success && !result.Combined.Contains("failed", StringComparison.OrdinalIgnoreCase)
            && !result.Combined.Contains("cannot", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Drops a TCP transport. Needed before reconnecting, otherwise a stale "offline" entry
    /// makes every subsequent adb command fail with "device offline".
    /// </summary>
    public async Task DisconnectAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        await RunAsync(
            ["disconnect", endpoint],
            cancellationToken,
            TimeSpan.FromSeconds(8)).ConfigureAwait(false);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // best effort
        }
    }
}
