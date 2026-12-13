using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Portglass.App;

/// <summary>
/// Turns "adb connect failed" into something actionable.
/// </summary>
/// <remarks>
/// The three outcomes mean very different things:
/// <list type="bullet">
/// <item>refused — the host answered, nothing is listening. On Huawei/Honor phones this is
/// what happens right after the USB cable is pulled: adbd drops out of TCP mode unless
/// "Allow ADB debugging in charge-only mode" is enabled.</item>
/// <item>timeout — nothing answered at all, which is the AP-isolation case.</item>
/// <item>open but adb refuses — the phone is reachable, adb itself said no.</item>
/// </list>
/// </remarks>
public static class NetworkDiagnostics
{
    public enum PortState
    {
        Open,
        Refused,
        Timeout,
        Error,
    }

    public sealed record Result(PortState Port, bool PingOk, bool HasArpEntry, string Advice);

    public static async Task<Result> ExplainAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        (string host, int port) = SplitEndpoint(endpoint);

        PortState state = await ProbePortAsync(host, port, TimeSpan.FromMilliseconds(1500), cancellationToken)
            .ConfigureAwait(false);
        bool pingOk = await PingAsync(host).ConfigureAwait(false);
        bool hasArp = HasArpEntry(host);

        string advice = state switch
        {
            PortState.Open =>
                "端口可达但 adb 拒绝连接：手机上可能已关闭 USB 调试，或 adbd 已经退出。",

            PortState.Refused =>
                "手机主动拒绝连接，说明它在线但 5555 没有在监听 —— 拔线后 adbd 退出了 TCP 模式。"
                + "请在手机「开发者选项」里开启「仅充电模式下允许 ADB 调试」，并关闭「连接 USB 时总是提示」，"
                + "然后插线重新点一次 ⇄。",

            _ when pingOk =>
                "能 ping 通但 5555 不通：adbd 没有在监听，插线后点一次 ⇄ 重新开启。",

            _ when !hasArp =>
                "本机连手机的二层都不通（ARP 表里没有它），基本可以确定是路由器开启了客户端隔离。"
                + "可尝试：让手机连和电脑相同的 5G SSID；用手机开热点让电脑连；或用 Tailscale 组网。",

            _ =>
                "ARP 有记录但端口不通：可能是手机侧防火墙，或 adbd 未监听 5555。",
        };

        return new Result(state, pingOk, hasArp, advice);
    }

    private static (string Host, int Port) SplitEndpoint(string endpoint)
    {
        int colon = endpoint.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(endpoint[(colon + 1)..], out int port))
        {
            return (endpoint, 5555);
        }

        return (endpoint[..colon], port);
    }

    private static async Task<PortState> ProbePortAsync(
        string host,
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return client.Connected ? PortState.Open : PortState.Error;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            return PortState.Refused;
        }
        catch (OperationCanceledException)
        {
            return PortState.Timeout;
        }
        catch
        {
            return PortState.Error;
        }
    }

    private static async Task<bool> PingAsync(string host)
    {
        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(host, 1200).ConfigureAwait(false);
            return reply.Status == IPStatus.Success;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Reads the ARP table via arp.exe; no admin rights needed for a lookup.</summary>
    private static bool HasArpEntry(string host)
    {
        try
        {
            var psi = new ProcessStartInfo("arp.exe")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-a");
            psi.ArgumentList.Add(host);

            using var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2000);

            return output.Contains(host, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }
}
