using System.Net;
using System.Net.Sockets;
using System.Text;
using Portglass.Core.Protocol;

namespace Portglass.Adb;

/// <summary>
/// A live scrcpy session: the reverse tunnel is up, the device-side server is running and
/// the video (and optionally control) sockets are connected and handshaken.
/// </summary>
public sealed class ScrcpySession : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly TcpClient _videoClient;
    private readonly TcpClient? _controlClient;
    private readonly System.Diagnostics.Process _serverProcess;
    private readonly AdbClient _adb;
    private readonly StringBuilder _serverLog = new();
    private readonly ControlMessageWriter? _control;
    private readonly CancellationTokenSource _drainCts = new();
    private readonly Task? _drainTask;
    private bool _disposed;

    private ScrcpySession(
        AdbClient adb,
        TcpListener listener,
        System.Diagnostics.Process serverProcess,
        TcpClient videoClient,
        TcpClient? controlClient,
        string serial,
        string deviceName,
        CodecId codec,
        ScrcpyServerOptions options,
        StringBuilder serverLog)
    {
        _adb = adb;
        _listener = listener;
        _serverProcess = serverProcess;
        _videoClient = videoClient;
        _controlClient = controlClient;
        Serial = serial;
        DeviceName = deviceName;
        Codec = codec;
        Options = options;
        _serverLog = serverLog;

        if (controlClient is not null)
        {
            _control = new ControlMessageWriter(controlClient.GetStream());

            // The device pushes clipboard updates and acks on the same socket. They must be
            // read continuously, otherwise the device's writer eventually blocks.
            _drainTask = Task.Run(() => ReadDeviceMessagesAsync(controlClient, _drainCts.Token));
        }
    }

    /// <summary>Raised for every message the device pushes (clipboard, ack, UHID output).</summary>
    public event Action<DeviceMessage>? DeviceMessageReceived;

    /// <summary>Writes touch/key/clipboard events; <c>null</c> when no control socket exists.</summary>
    public ControlMessageWriter? Control => _control;

    public string Serial { get; }
    public string DeviceName { get; }
    public CodecId Codec { get; }
    public ScrcpyServerOptions Options { get; }

    public Stream VideoStream => _videoClient.GetStream();
    public Stream? ControlStream => _controlClient?.GetStream();

    /// <summary>Whatever the device-side server wrote to stdout/stderr so far.</summary>
    public string ServerLog
    {
        get
        {
            lock (_serverLog)
            {
                return _serverLog.ToString();
            }
        }
    }

    public static async Task<ScrcpySession> ConnectAsync(
        AdbClient adb,
        string serial,
        string serverJarPath,
        ScrcpyServerOptions? options = null,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new ScrcpyServerOptions();

        if (!File.Exists(serverJarPath))
        {
            throw new FileNotFoundException("scrcpy-server.jar not found", serverJarPath);
        }

        log?.Invoke($"pushing {Path.GetFileName(serverJarPath)} ...");
        await adb.PushAsync(serial, serverJarPath, options.RemoteJarPath, cancellationToken)
            .ConfigureAwait(false);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        log?.Invoke($"listening on 127.0.0.1:{port}, scid={options.Scid}");

        System.Diagnostics.Process? server = null;
        TcpClient? video = null;
        TcpClient? control = null;
        var serverLog = new StringBuilder();

        try
        {
            await adb.AddReverseAsync(serial, options.SocketName, port, cancellationToken)
                .ConfigureAwait(false);
            log?.Invoke("reverse tunnel ready, starting server ...");

            server = adb.StartShell(serial, options.BuildServerCommand());
            CaptureOutput(server, serverLog);

            video = await AcceptWithTimeoutAsync(listener, TimeSpan.FromSeconds(20), cancellationToken)
                .ConfigureAwait(false);

            if (video is null)
            {
                string tail = Tail(serverLog.ToString(), 12);
                throw new AdbException(
                    "the device never connected back for video. Server output:\n" + tail);
            }

            var (deviceName, codec) = await ReadHandshakeAsync(video, cancellationToken).ConfigureAwait(false);
            log?.Invoke($"handshake ok: device='{deviceName}', codec={codec.ToDisplayName()}");

            control = await AcceptWithTimeoutAsync(listener, TimeSpan.FromSeconds(10), cancellationToken)
                .ConfigureAwait(false);

            if (control is null)
            {
                log?.Invoke("warning: no control socket; input forwarding will be unavailable");
            }

            return new ScrcpySession(
                adb, listener, server, video, control,
                serial, deviceName, codec, options, serverLog);
        }
        catch
        {
            video?.Dispose();
            control?.Dispose();
            TryKill(server);
            listener.Stop();

            try
            {
                await adb.RemoveReverseAsync(serial, options.SocketName, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // best effort
            }

            throw;
        }
    }

    private static async Task<TcpClient?> AcceptWithTimeoutAsync(
        TcpListener listener,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            return await listener.AcceptTcpClientAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<(string DeviceName, CodecId Codec)> ReadHandshakeAsync(
        TcpClient client,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[VideoHeader.DeviceNameBytes + 4];
        await client.GetStream().ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);

        string name = VideoHeader.ParseDeviceName(buffer.AsSpan(0, VideoHeader.DeviceNameBytes));
        CodecId codec = Scid.ParseCodecId(buffer.AsSpan(VideoHeader.DeviceNameBytes, 4));
        return (name, codec);
    }

    private async Task ReadDeviceMessagesAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var reader = new DeviceMessageReader(client.GetStream());

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                DeviceMessage? message = await reader.TryReadAsync(cancellationToken).ConfigureAwait(false);
                if (message is null)
                {
                    break;
                }

                try
                {
                    DeviceMessageReceived?.Invoke(message);
                }
                catch (Exception)
                {
                    // A subscriber must not be able to kill the reader.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
        catch (ObjectDisposedException)
        {
            // socket closed under us
        }
        catch (IOException)
        {
            // device went away
        }
    }

    private static void CaptureOutput(System.Diagnostics.Process process, StringBuilder sink)    {
        process.OutputDataReceived += (_, e) => Append(sink, e.Data);
        process.ErrorDataReceived += (_, e) => Append(sink, e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    private static void Append(StringBuilder sink, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (sink)
        {
            sink.AppendLine(line);
        }
    }

    private static string Tail(string text, int lines)
    {
        string[] all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('\n', all.TakeLast(lines)).TrimEnd();
    }

    private static void TryKill(System.Diagnostics.Process? process)
    {
        if (process is null)
        {
            return;
        }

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

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _drainCts.Cancel();
        }
        catch
        {
            // best effort
        }

        try
        {
            _videoClient.Dispose();
            _controlClient?.Dispose();
        }
        catch
        {
            // best effort
        }

        try
        {
            // Kill by scid only: pkill -f scrcpy would take down other sessions.
            await _adb.KillServerAsync(Serial, Options.Scid, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // best effort
        }

        TryKill(_serverProcess);
        _serverProcess.Dispose();

        try
        {
            await _adb.RemoveReverseAsync(Serial, Options.SocketName, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // best effort
        }

        _listener.Stop();

        if (_drainTask is not null)
        {
            try
            {
                await _drainTask.ConfigureAwait(false);
            }
            catch
            {
                // already swallowed inside the loop
            }
        }

        _drainCts.Dispose();
    }
}
