using System.Net;
using FreeSpace.TestKit;
using FreeSpace.Web.Lan;

namespace FreeSpace.Web.Tests.Lan;

/// <summary>Turns "LAN mode is on" plus the machine's addresses into the concrete URLs, host names and certificate names the site needs.</summary>
public sealed class LanPlanTests
{
    private static LanAddresses Addresses(params string[] ips) => new(ips.Length == 0 ? null : IPAddress.Parse(ips[0]), ips.Select(IPAddress.Parse).ToList());

    private static LanPlan Plan(LanAddresses addresses, string? baseUrl = null, string? hosts = null, int port = 5443)
        => LanPlan.Create(new LanSettings { Enabled = true, HttpsPort = port }, addresses, "LAB-PC", baseUrl, hosts);

    [Fact] public void Create_PublicBaseUrlPointsAtThePrimaryAddressAndPort() => Assert.Equal("https://192.168.1.20:5443", Plan(Addresses("192.168.1.20")).PublicBaseUrl);

    [Fact] public void Create_CustomPortIsUsed() => Assert.Equal("https://192.168.1.20:8443", Plan(Addresses("192.168.1.20"), port: 8443).PublicBaseUrl);

    [Fact]
    public void Create_ExplicitPublicBaseUrl_IsNeverOverridden()
        => Assert.Equal("https://freespace.college.edu", Plan(Addresses("192.168.1.20"), baseUrl: "https://freespace.college.edu").PublicBaseUrl);

    [Fact]
    public void Create_AllowedHosts_ListsLoopbackMachineNameAndEveryAddress()
    {
        string[] hosts = Plan(Addresses("192.168.1.20", "10.0.0.8")).AllowedHosts.Split(';');
        Assert.True(new[] { "localhost", "127.0.0.1", "lab-pc", "192.168.1.20", "10.0.0.8" }.All(hosts.Contains));
    }

    [Fact]
    public void Create_ExplicitAllowedHosts_IsNeverOverridden() => Assert.Equal("only.this.host", Plan(Addresses("192.168.1.20"), hosts: "only.this.host").AllowedHosts);

    [Fact]
    public void Create_NoNetwork_FallsBackToLocalhostAndFlagsIt()
    {
        LanPlan plan = Plan(Addresses());
        Assert.Equal("https://localhost:5443", plan.PublicBaseUrl);
        Assert.False(plan.HasNetworkAddress);
    }

    [Fact]
    public void Create_CertificateNames_IncludeLocalhostMachineNameAndAddresses()
    {
        LanPlan plan = Plan(Addresses("192.168.1.20"));
        Assert.True(plan.CertificateDnsNames.Contains("localhost") && plan.CertificateDnsNames.Contains("lab-pc"));
        Assert.True(plan.CertificateAddresses.Any(address => address.ToString() == "127.0.0.1") && plan.CertificateAddresses.Any(address => address.ToString() == "192.168.1.20"));
    }

    [Fact]
    public void Create_MachineNameWithSpaces_IsDroppedFromTheNames()
    {
        LanPlan plan = LanPlan.Create(new LanSettings { Enabled = true }, Addresses("192.168.1.20"), "My Laptop", null, null);
        Assert.DoesNotContain("my laptop", plan.AllowedHosts);
    }

    [Fact]
    public void Create_PhoneUrls_AreOnePerAddress() => Assert.Equal(["https://192.168.1.20:5443", "https://10.0.0.8:5443"], Plan(Addresses("192.168.1.20", "10.0.0.8")).PhoneUrls.ToArray());

    [Fact]
    public void Create_SettingsDefaults_AreOffWithTheStandardPort()
    {
        LanSettings defaults = new();
        Assert.False(defaults.Enabled);
        Assert.Equal(5443, defaults.HttpsPort);
    }

    private static LanPlan Pinned(string? address, params string[] detected)
        => LanPlan.Create(new LanSettings { Enabled = true, Address = address }, Addresses(detected), "LAB-PC", null, null);

    [Fact] public void CreateWithAddress_PinnedAddressBecomesTheQrBaseUrl() => Assert.Equal("https://192.168.137.1:5443", Pinned("192.168.137.1", "192.168.1.20").PublicBaseUrl);

    [Fact] public void CreateWithAddress_PinnedAddressNotOnAnyAdapter_IsStillInTheCertificate() => Assert.True(Pinned("192.168.137.1").CertificateAddresses.Any(address => address.ToString() == "192.168.137.1"));

    [Fact] public void CreateWithAddress_DetectedAddressesRemainAsAlternatives() => Assert.Equal(["https://192.168.137.1:5443", "https://192.168.1.20:5443"], Pinned("192.168.137.1", "192.168.1.20").PhoneUrls.ToArray());

    [Fact] public void CreateWithAddress_TextThatIsNotAnAddress_IsIgnored() => Assert.Equal("https://192.168.1.20:5443", Pinned("not-an-ip", "192.168.1.20").PublicBaseUrl);

    [Fact] public void CreateWithAddress_Ipv6Text_IsIgnored() => Assert.Equal("https://192.168.1.20:5443", Pinned("fe80::1", "192.168.1.20").PublicBaseUrl);

    [Fact] public void CreateWithAddress_SurroundingWhitespace_IsTrimmed() => Assert.Equal("https://10.1.1.1:5443", Pinned("  10.1.1.1 ", "192.168.1.20").PublicBaseUrl);
}
