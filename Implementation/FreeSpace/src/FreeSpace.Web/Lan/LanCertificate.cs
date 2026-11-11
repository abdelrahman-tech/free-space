using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FreeSpace.Web.Lan;

/// <summary>
/// A self-signed HTTPS certificate for demos on a local network. Phones only expose the browser crypto API on HTTPS, and a public
/// certificate authority cannot issue a certificate for a private address, so the host creates its own and the user accepts it once.
/// </summary>
public static class LanCertificate
{
    private const int ValidityDays = 800;                  // browsers reject self-issued certificates valid for more than 825 days
    private const int RenewBeforeExpiryDays = 30;
    private static readonly TimeSpan BackdateBy = TimeSpan.FromDays(1);   // tolerates a phone whose clock runs slow

    public static X509Certificate2 Create(IReadOnlyCollection<string> dnsNames, IReadOnlyCollection<IPAddress> addresses, DateTimeOffset now)
        => LoadFromPfx(CreatePfx(dnsNames, addresses, now));

    /// <summary>Windows imports a PFX key as non-exportable unless asked otherwise; the Exportable flag keeps the returned certificate usable for a later Export.</summary>
    private static X509Certificate2 LoadFromPfx(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);

    private static byte[] CreatePfx(IReadOnlyCollection<string> dnsNames, IReadOnlyCollection<IPAddress> addresses, DateTimeOffset now)
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=Free Space (local network)", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        foreach (string dnsName in dnsNames) names.AddDnsName(dnsName);
        foreach (IPAddress address in addresses) names.AddIpAddress(address);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using X509Certificate2 selfSigned = request.CreateSelfSigned(now - BackdateBy, now.AddDays(ValidityDays));
        return selfSigned.Export(X509ContentType.Pfx);
    }

    public static bool Covers(X509Certificate2 certificate, IReadOnlyCollection<string> dnsNames, IReadOnlyCollection<IPAddress> addresses, DateTimeOffset now)
    {
        if (!certificate.HasPrivateKey) return false;
        if (now < new DateTimeOffset(certificate.NotBefore) || now.AddDays(RenewBeforeExpiryDays) > new DateTimeOffset(certificate.NotAfter)) return false;
        X509Extension? raw = certificate.Extensions["2.5.29.17"];
        if (raw is null) return false;
        X509SubjectAlternativeNameExtension san = new(raw.RawData, raw.Critical);
        HashSet<string> presentNames = new(san.EnumerateDnsNames(), StringComparer.OrdinalIgnoreCase);
        HashSet<string> presentAddresses = san.EnumerateIPAddresses().Select(address => address.ToString()).ToHashSet();
        return dnsNames.All(presentNames.Contains) && addresses.All(address => presentAddresses.Contains(address.ToString()));
    }

    /// <summary>Reuses the certificate stored at <paramref name="path"/> while it still fits; otherwise issues and stores a new one.</summary>
    public static X509Certificate2 LoadOrCreate(string path, IReadOnlyCollection<string> dnsNames, IReadOnlyCollection<IPAddress> addresses, DateTimeOffset now)
    {
        if (File.Exists(path))
        {
            try
            {
                X509Certificate2 existing = X509CertificateLoader.LoadPkcs12FromFile(path, null);
                if (Covers(existing, dnsNames, addresses, now)) return existing;
                existing.Dispose();
            }
            catch (CryptographicException)
            {
                // unreadable or corrupt: fall through and replace it
            }
        }
        byte[] pfx = CreatePfx(dnsNames, addresses, now);   // the bytes are written as created: never re-exported from a loaded certificate
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        File.WriteAllBytes(path, pfx);
        // Windows' TLS stack (SChannel) cannot use an ephemeral key, so the certificate is loaded from the PFX, not used straight from creation
        return LoadFromPfx(pfx);
    }
}
