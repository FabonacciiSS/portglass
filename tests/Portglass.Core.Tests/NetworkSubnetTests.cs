using System.Net;
using Portglass.Core;
using Xunit;

namespace Portglass.Core.Tests;

public class NetworkSubnetTests
{
    [Theory]
    [InlineData("192.168.1.85", 23, "192.168.1.134", true)]   // /23 covers 192.168.0-1.x
    [InlineData("192.168.1.85", 24, "192.168.1.134", true)]
    [InlineData("192.168.1.85", 24, "192.168.51.134", false)] // the Pixel on another router
    [InlineData("192.168.1.85", 23, "192.168.2.10", false)]
    [InlineData("10.0.0.1", 8, "10.255.0.9", true)]
    [InlineData("10.0.0.1", 8, "11.0.0.1", false)]
    public void Compares_ipv4_prefixes(string local, int prefix, string remote, bool expected)
    {
        Assert.Equal(expected, NetworkSubnet.IsInSameSubnet(
            IPAddress.Parse(local), IPAddress.Parse(remote), prefix));
    }

    [Fact]
    public void Rejects_ipv6_and_bad_prefixes()
    {
        Assert.False(NetworkSubnet.IsInSameSubnet(IPAddress.Parse("::1"), IPAddress.Parse("::1"), 128));
        Assert.False(NetworkSubnet.IsInSameSubnet(IPAddress.Parse("192.168.1.1"), IPAddress.Parse("192.168.1.2"), 33));
        Assert.False(NetworkSubnet.IsInSameSubnet(IPAddress.Parse("192.168.1.1"), IPAddress.Parse("192.168.1.2"), -1));
    }

    [Fact]
    public void Remembers_the_machine_has_some_local_address()
    {
        // Every CI/dev machine has at least one non-loopback IPv4 or none; the call must not
        // throw and must return either a subnet string or null.
        string? local = NetworkSubnet.FindLocalAddressInSameSubnet("192.168.1.1");
        Assert.True(local is null || local.Contains('/'));
    }
}
