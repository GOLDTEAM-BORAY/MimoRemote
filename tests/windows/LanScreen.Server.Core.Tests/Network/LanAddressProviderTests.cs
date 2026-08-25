using System.Net;
using LanScreen.Server.Core.Network;

namespace LanScreen.Server.Core.Tests.Network;

public sealed class LanAddressProviderTests
{
    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.1.2", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("192.168.43.20", true)]
    [InlineData("10.0.0.8", true)]
    [InlineData("172.16.1.8", true)]
    [InlineData("8.8.8.8", false)]
    public void AddressFilterAcceptsOnlyPrivateLanIpv4(string value, bool expected)
    {
        Assert.Equal(expected, LanAddressProvider.IsUsable(IPAddress.Parse(value)));
    }
}
