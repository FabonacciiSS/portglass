using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Portglass.Core;

/// <summary>
/// Subnet helpers used to explain wireless failures. "adb connect timed out" has two very
/// different causes - a router isolating clients, or the phone simply being on another
/// network - and only the first one is worth retrying.
/// </summary>
public static class NetworkSubnet
{
    /// <summary>True when both addresses sit in the same IPv4 prefix of the given length.</summary>
    public static bool IsInSameSubnet(IPAddress a, IPAddress b, int prefixLength)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork ||
            b.AddressFamily != AddressFamily.InterNetwork ||
            prefixLength is < 0 or > 32)
        {
            return false;
        }

        uint left = ToUInt(a);
        uint right = ToUInt(b);
        uint mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);

        return (left & mask) == (right & mask);
    }

    /// <summary>
    /// Returns the local address that shares a subnet with <paramref name="remoteIp"/>, or
    /// null when this machine has no route into that network at all.
    /// </summary>
    public static string? FindLocalAddressInSameSubnet(string remoteIp)
    {
        if (!IPAddress.TryParse(remoteIp, out IPAddress? remote) ||
            remote.AddressFamily != AddressFamily.InterNetwork)
        {
            return null;
        }

        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            foreach (UnicastIPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                if (IsInSameSubnet(unicast.Address, remote, unicast.PrefixLength))
                {
                    return $"{unicast.Address}/{unicast.PrefixLength}";
                }
            }
        }

        return null;
    }

    private static uint ToUInt(IPAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }
}
