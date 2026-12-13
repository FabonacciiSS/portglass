using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Portglass.App;

/// <summary>
/// Turns "adb connect failed" into something actionable. The common failure on consumer
/// routers is client isolation: the phone has Wi-Fi and can reach the gateway, but two
/// clients simply cannot see each other, which no amount of retrying will fix.
/// </summary>
public static class NetworkDiagnostics
{
    public sealed record Result(bool PortReachable, bool PingOk, bool HasArpEntry, string Advice);

    public static async Task<Result> ExplainAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        (string host, int port) = SplitEndpoint(endpoint);

        bool portReachable = await IsPortOpenAsync(host, port, TimeSpan.FromMilliseconds(1200), cancellationToken)
            .ConfigureAwait(false);
        bool pingOk = await PingAsync(host).ConfigureAwait(false);
        bool hasArp = HasArpEntry(host);

        string advice;

        if (portReachable)
        {
            advice = "端口可达但 adb 拒绝连接：手机上可能已关闭 USB 调试，或 adbd 退出了。";
        }
        else if (pingOk)
        {
            advice = "能 ping 通但 5555 端口不通：手机端 adbd 没有在监听，重新插线点一次 ⇄。";
        }
        else if (!hasArp)
        {
            advice = "本机连手机的二层都不通（ARP 表里没有它），基本可以确定是路由器开启了客户端隔离（AP isolation）。"
                + "可尝试：让手机连和电脑相同的 5G SSID；用手机开热点让电脑连；或用 Tailscale 组网。";
        }
        else
        {
            advice = "ARP 有记录但端口不通：可能是手机侧防火墙，或 adbd 未监听 5555。";
        }

        return new Result(portReachable, pingOk, hasArp, advice);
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

    private static async Task<bool> IsPortOpenAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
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
