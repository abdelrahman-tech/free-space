using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FreeSpace.TestKit;
using FreeSpace.Web.Lan;

namespace FreeSpace.Web.Tests.Lan;

/// <summary>The self-signed HTTPS certificate that lets phones use the browser's crypto API over the WLAN.</summary>
public sealed class LanCertificateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress[] Lan = [IPAddress.Parse("192.168.1.20")];

    private static (List<string> Dns, List<IPAddress> Ips) NamesOf(X509Certificate2 certificate)
    {
        X509Extension raw = certificate.Extensions["2.5.29.17"]!;
        X509SubjectAlternativeNameExtension san = new(raw.RawData, raw.Critical);
        return (san.EnumerateDnsNames().ToList(), san.EnumerateIPAddresses().ToList());
    }

    private static string TempPfx() => Path.Combine(Path.GetTempPath(), "fs-cert-" + Guid.NewGuid().ToString("N"), "lan.pfx");

    [Fact] public void Create_ListsEveryDnsNameInTheCertificate() => Assert.Contains("localhost", NamesOf(LanCertificate.Create(["localhost", "pc-lab"], Lan, Now)).Dns);

    [Fact] public void Create_ListsEveryIpAddressInTheCertificate() => Assert.Contains(Lan[0], NamesOf(LanCertificate.Create(["localhost"], Lan, Now)).Ips);

    [Fact] public void Create_ContainsThePrivateKey() => Assert.True(LanCertificate.Create(["localhost"], Lan, Now).HasPrivateKey);

    [Fact]
    public void Create_ValidityStaysUnderTheEightHundredTwentyFiveDayLimitBrowsersEnforce()
    {
        X509Certificate2 certificate = LanCertificate.Create(["localhost"], Lan, Now);
        Assert.True((certificate.NotAfter - certificate.NotBefore).TotalDays <= 825);
    }

    [Fact] public void Create_StartsBeforeNowSoAPhoneWithASlowClockStillTrustsIt() => Assert.True(new DateTimeOffset(LanCertificate.Create(["localhost"], Lan, Now).NotBefore) < Now);

    [Fact]
    public void Create_IsMarkedForServerAuthentication()
    {
        X509EnhancedKeyUsageExtension usage = LanCertificate.Create(["localhost"], Lan, Now).Extensions.OfType<X509EnhancedKeyUsageExtension>().Single();
        Assert.Contains("1.3.6.1.5.5.7.3.1", usage.EnhancedKeyUsages.Cast<Oid>().Select(oid => oid.Value ?? "").ToList());
    }

    [Fact] public void Create_IsNotACertificateAuthority() => Assert.False(LanCertificate.Create(["localhost"], Lan, Now).Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority);

    [Fact]
    public void Covers_TheNamesItWasCreatedFor_IsTrue()
        => Assert.True(LanCertificate.Covers(LanCertificate.Create(["localhost", "pc"], Lan, Now), ["localhost", "pc"], Lan, Now));

    [Fact]
    public void Covers_ANewlyAppearedIpAddress_IsFalse()
        => Assert.False(LanCertificate.Covers(LanCertificate.Create(["localhost"], Lan, Now), ["localhost"], [Lan[0], IPAddress.Parse("10.0.0.7")], Now));

    [Fact]
    public void Covers_ANewDnsName_IsFalse() => Assert.False(LanCertificate.Covers(LanCertificate.Create(["localhost"], Lan, Now), ["localhost", "renamed-pc"], Lan, Now));

    [Fact]
    public void Covers_ASubsetOfTheNames_IsTrue()
        => Assert.True(LanCertificate.Covers(LanCertificate.Create(["localhost", "pc"], [Lan[0], IPAddress.Parse("10.0.0.7")], Now), ["localhost"], Lan, Now));

    [Fact]
    public void Covers_ACertificateExpiringWithinThirtyDays_IsFalse()
    {
        X509Certificate2 certificate = LanCertificate.Create(["localhost"], Lan, Now);
        Assert.False(LanCertificate.Covers(certificate, ["localhost"], Lan, new DateTimeOffset(certificate.NotAfter).AddDays(-29)));
    }

    [Fact]
    public void Covers_AnExpiredCertificate_IsFalse()
    {
        X509Certificate2 certificate = LanCertificate.Create(["localhost"], Lan, Now);
        Assert.False(LanCertificate.Covers(certificate, ["localhost"], Lan, new DateTimeOffset(certificate.NotAfter).AddDays(1)));
    }

    [Fact]
    public void Covers_ACertificateWithoutAPrivateKey_IsFalse()
    {
        X509Certificate2 publicOnly = X509CertificateLoader.LoadCertificate(LanCertificate.Create(["localhost"], Lan, Now).Export(X509ContentType.Cert));
        Assert.False(LanCertificate.Covers(publicOnly, ["localhost"], Lan, Now));
    }

    [Fact]
    public void LoadOrCreate_FirstRun_WritesTheFileAndCreatesMissingFolders()
    {
        string path = TempPfx();
        LanCertificate.LoadOrCreate(path, ["localhost"], Lan, Now);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void LoadOrCreate_SecondRun_ReusesTheSameCertificate()
    {
        string path = TempPfx();
        string first = LanCertificate.LoadOrCreate(path, ["localhost"], Lan, Now).Thumbprint;
        Assert.Equal(first, LanCertificate.LoadOrCreate(path, ["localhost"], Lan, Now).Thumbprint);
    }

    [Fact]
    public void LoadOrCreate_LoadedCertificateKeepsItsPrivateKey() => Assert.True(LanCertificate.LoadOrCreate(TempPfx(), ["localhost"], Lan, Now).HasPrivateKey);

    [Fact]
    public void LoadOrCreate_CorruptFile_IsReplacedInsteadOfCrashing()
    {
        string path = TempPfx();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "this is not a certificate");
        Assert.True(LanCertificate.LoadOrCreate(path, ["localhost"], Lan, Now).HasPrivateKey);
    }

    [Fact]
    public void LoadOrCreate_NetworkChanged_IssuesANewCertificateForTheNewAddress()
    {
        string path = TempPfx();
        string old = LanCertificate.LoadOrCreate(path, ["localhost"], Lan, Now).Thumbprint;
        X509Certificate2 renewed = LanCertificate.LoadOrCreate(path, ["localhost"], [IPAddress.Parse("10.0.0.7")], Now);
        Assert.True(old != renewed.Thumbprint);
        Assert.Contains(IPAddress.Parse("10.0.0.7"), NamesOf(renewed).Ips);
    }

    [Fact]
    public void LoadOrCreate_ExpiredFile_IsRenewed()
    {
        string path = TempPfx();
        string old = LanCertificate.LoadOrCreate(path, ["localhost"], Lan, Now).Thumbprint;
        Assert.True(old != LanCertificate.LoadOrCreate(path, ["localhost"], Lan, Now.AddDays(900)).Thumbprint);
    }

    [Fact]
    public void Create_CertificateCanBeExportedAgain() => Assert.True(LanCertificate.Create(["localhost"], Lan, Now).Export(X509ContentType.Pfx).Length > 0);

    [Fact]
    public void LoadOrCreate_ReturnedCertificateCanBeExportedAgain() => Assert.True(LanCertificate.LoadOrCreate(TempPfx(), ["localhost"], Lan, Now).Export(X509ContentType.Pfx).Length > 0);
}
