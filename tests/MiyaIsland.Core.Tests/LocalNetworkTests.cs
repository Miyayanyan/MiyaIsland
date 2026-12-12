using System.Net;
using System.Net.NetworkInformation;
using MiyaIsland.Transfer;

namespace MiyaIsland.Core.Tests;

public class LocalNetworkTests
{
    private static LocalNetwork Home => new("wlan0", "Wi-Fi", "Intel Wi-Fi 6E",
        NetworkInterfaceType.Wireless80211, IPAddress.Parse("192.168.31.77"), 24,
        [IPAddress.Parse("192.168.31.1")], true);

    [Theory]
    [InlineData("Wintun Userspace Tunnel")]
    [InlineData("Clash Meta")]
    [InlineData("WireGuard Tunnel")]
    [InlineData("Microsoft Wi-Fi Direct Virtual Adapter")]
    [InlineData("TAP-Windows Adapter V9")]
    [InlineData("Tailscale")]
    [InlineData("Hyper-V Virtual Ethernet Adapter")]
    [InlineData("Cisco AnyConnect")]
    public void FilterVirtualEvenIfReportedAsWireless(string description)
    {
        var vpn = Home with { Id = "vpn", Description = description };
        Assert.Equal(Home.Address, Assert.Single(LocalNetwork.Rank([vpn, Home])).Address);
        Assert.Null(LocalNetwork.Automatic(LocalNetwork.Rank([vpn])));
    }

    [Fact]
    public void PreferPhysicalWifiToEthernetAndUnknownTun()
    {
        var home = Home;
        var cable = home with { Type = NetworkInterfaceType.Ethernet, Id = "0", Name = "LAN" };
        var tunnel = home with { Type = NetworkInterfaceType.Tunnel, Id = "1" };
        var ranked = LocalNetwork.Rank([cable, tunnel, home]);
        Assert.Same(home, LocalNetwork.Automatic(ranked));
        Assert.Equal(2, ranked.Length);
        Assert.Null(LocalNetwork.Automatic(LocalNetwork.Rank([cable, tunnel])));
    }

    [Theory]
    [InlineData("172.20.10.2",28,"172.20.10.1",true)]
    [InlineData("10.30.0.4",16,"10.30.128.1",true)]
    [InlineData("192.168.2.128",24,"192.168.3.1",false)]
    [InlineData("192.168.3.120",24,"0.0.0.0",false)]
    [InlineData("192.168.3.120",32,"192.168.3.1",false)]
    [InlineData("169.254.3.10",16,"169.254.3.1",false)]
    [InlineData("203.0.113.4",24,"203.0.113.1",false)]
    public void ValidateSubnetAndGateway(string ip, int prefix, string gateway, bool selected)
    {
        var card = Home with { Address = IPAddress.Parse(ip), Prefix = prefix, Gateways = [IPAddress.Parse(gateway)] };
        Assert.Equal(selected, LocalNetwork.Automatic(LocalNetwork.Rank([card])) != null);
    }

    [Fact]
    public void AmbiguousAndDisconnectedNetworksRequireConfirmation()
    {
        var home = Home;
        var other = home with { Id = "wlan1" };
        Assert.Null(LocalNetwork.Automatic(LocalNetwork.Rank([other, home])));
        Assert.Null(LocalNetwork.Automatic(LocalNetwork.Rank([home with { Gateways = [] }])));
        Assert.Null(LocalNetwork.Automatic([]));
        Assert.Same(home, LocalNetwork.Automatic(LocalNetwork.Rank([other with { Dhcp = false }, home])));
    }

    [Fact]
    public void StopWhenAdapterAddressOrGatewayChanges()
    {
        var a = Home;
        Assert.True(a.SameBinding(Home));
        Assert.False(a.SameBinding(a with { Id = "wlan1" }));
        Assert.False(a.SameBinding(a with { Address = IPAddress.Parse("192.168.31.78") }));
        Assert.False(a.SameBinding(a with { Gateways = [IPAddress.Parse("192.168.31.2")] }));
    }
}
