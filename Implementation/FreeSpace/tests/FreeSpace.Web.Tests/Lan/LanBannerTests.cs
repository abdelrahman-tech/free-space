using System.Net;
using FreeSpace.TestKit;
using FreeSpace.Web.Lan;

namespace FreeSpace.Web.Tests.Lan;

/// <summary>The text printed at startup: it is the only instruction a demo operator reads, so it must name the URL, the warning and the firewall step.</summary>
public sealed class LanBannerTests
{
    private static LanPlan PlanFor(params string[] ips)
        => LanPlan.Create(new LanSettings { Enabled = true }, new LanAddresses(ips.Length == 0 ? null : IPAddress.Parse(ips[0]), ips.Select(IPAddress.Parse).ToList()), "lab-pc", null, null);

    [Fact] public void Render_NamesTheUrlPhonesShouldOpen() => Assert.Contains("https://192.168.1.20:5443", LanBanner.Render(PlanFor("192.168.1.20"), 5443));

    [Fact] public void Render_NamesTheUrlForThisComputer() => Assert.Contains("https://localhost:5443", LanBanner.Render(PlanFor("192.168.1.20"), 5443));

    [Fact] public void Render_ExplainsTheOneTimeCertificateWarning() => Assert.Contains("certificate", LanBanner.Render(PlanFor("192.168.1.20"), 5443));

    [Fact]
    public void Render_GivesTheWindowsFirewallCommandForTheConfiguredPort()
        => Assert.Contains("localport=8443", LanBanner.Render(PlanFor("192.168.1.20"), 8443));

    [Fact]
    public void Render_NoNetwork_SaysSoInsteadOfPrintingAPhoneUrl()
    {
        string text = LanBanner.Render(PlanFor(), 5443);
        Assert.Contains("No network address", text);
        Assert.DoesNotContain("On phones", text);
    }

    [Fact]
    public void Render_SeveralAddresses_ListsAllOfThemAsAlternatives()
    {
        string text = LanBanner.Render(PlanFor("192.168.1.20", "10.0.0.8"), 5443);
        Assert.True(text.Contains("https://10.0.0.8:5443") && text.Contains("192.168.1.20"));
    }

    [Fact] public void Render_NeverContainsAPassword() => Assert.DoesNotContain("Password", LanBanner.Render(PlanFor("192.168.1.20"), 5443));
}
