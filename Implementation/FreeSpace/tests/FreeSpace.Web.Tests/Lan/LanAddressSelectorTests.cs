using System.Net;
using System.Net.NetworkInformation;
using FreeSpace.TestKit;
using FreeSpace.Web.Lan;

namespace FreeSpace.Web.Tests.Lan;

/// <summary>Which address should the phones be told to use? A PC often has Wi-Fi, a VPN, WSL and VirtualBox adapters at once.</summary>
public sealed class LanAddressSelectorTests
{
    private static NetworkAdapterInfo Adapter(string name, NetworkInterfaceType type, bool hasGateway, params string[] addresses)
        => new(name, type, IsUp: true, hasGateway, addresses.Select(IPAddress.Parse).ToList());

    private static string Text(IPAddress? address) => address?.ToString() ?? "none";

    [Fact] public void Select_NoAdapters_HasNoPrimary() => Assert.Equal("none", Text(LanAddressSelector.Select([]).Primary));

    [Fact]
    public void Select_OneEthernetAdapter_IsThePrimary()
        => Assert.Equal("192.168.1.20", Text(LanAddressSelector.Select([Adapter("Ethernet", NetworkInterfaceType.Ethernet, true, "192.168.1.20")]).Primary));

    [Fact]
    public void Select_LoopbackAndLinkLocalAddresses_AreIgnored()
    {
        LanAddresses result = LanAddressSelector.Select([Adapter("Wi-Fi", NetworkInterfaceType.Wireless80211, false, "127.0.0.1", "169.254.7.9", "0.0.0.0", "192.168.0.5")]);
        Assert.Equal(["192.168.0.5"], result.All.Select(Text).ToArray());
    }

    [Fact]
    public void Select_DownAdapter_IsIgnored()
    {
        NetworkAdapterInfo down = Adapter("Wi-Fi", NetworkInterfaceType.Wireless80211, true, "192.168.0.5") with { IsUp = false };
        Assert.Equal("none", Text(LanAddressSelector.Select([down]).Primary));
    }

    [Fact]
    public void Select_AdapterWithAGateway_BeatsOneWithout()
    {
        LanAddresses result = LanAddressSelector.Select([
            Adapter("vEthernet (WSL)", NetworkInterfaceType.Ethernet, false, "172.28.80.1"),
            Adapter("Wi-Fi", NetworkInterfaceType.Wireless80211, true, "192.168.1.44")]);
        Assert.Equal("192.168.1.44", Text(result.Primary));
    }

    [Fact]
    public void Select_WithoutGateways_VirtualAdaptersRankBelowRealOnes()
    {
        LanAddresses result = LanAddressSelector.Select([
            Adapter("VirtualBox Host-Only Network", NetworkInterfaceType.Ethernet, false, "192.168.56.1"),
            Adapter("Ethernet", NetworkInterfaceType.Ethernet, false, "10.0.0.8")]);
        Assert.Equal("10.0.0.8", Text(result.Primary));
        Assert.Equal(2, result.All.Count);
    }

    [Fact]
    public void Select_Ipv6OnlyAdapter_IsIgnored()
        => Assert.Equal("none", Text(LanAddressSelector.Select([Adapter("Wi-Fi", NetworkInterfaceType.Wireless80211, true, "fe80::1", "2001:db8::5")]).Primary));

    [Fact]
    public void Select_SameAddressOnTwoAdapters_AppearsOnce()
    {
        LanAddresses result = LanAddressSelector.Select([
            Adapter("Ethernet", NetworkInterfaceType.Ethernet, true, "10.1.1.2"), Adapter("Ethernet 2", NetworkInterfaceType.Ethernet, false, "10.1.1.2")]);
        Assert.Single(result.All);
    }

    [Fact]
    public void Select_SeveralAddressesOnOneAdapter_AreAllKept()
        => Assert.Equal(2, LanAddressSelector.Select([Adapter("Wi-Fi", NetworkInterfaceType.Wireless80211, true, "192.168.1.5", "192.168.1.6")]).All.Count);

    [Fact]
    public void Select_TunnelAndLoopbackAdapters_AreIgnored()
    {
        LanAddresses result = LanAddressSelector.Select([
            Adapter("VPN", NetworkInterfaceType.Tunnel, true, "10.8.0.2"), Adapter("lo", NetworkInterfaceType.Loopback, false, "127.0.0.1"),
            Adapter("Wi-Fi", NetworkInterfaceType.Wireless80211, true, "192.168.1.9")]);
        Assert.Equal(["192.168.1.9"], result.All.Select(Text).ToArray());
    }
}
