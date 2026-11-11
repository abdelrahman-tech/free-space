using System.Net;
using System.Net.NetworkInformation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FreeSpace.Web.Lan;

/// <summary>Switches the application into local-network mode before settings are validated, so the derived values count as configured.</summary>
internal static class LanMode
{
    public static void Apply(WebApplicationBuilder builder, IReadOnlyList<NetworkAdapterInfo> adapters, string machineName, TimeProvider clock)
    {
        LanSettings settings = builder.Configuration.GetSection($"{FreeSpace.Web.Configuration.FreeSpaceSettings.SectionName}:Lan").Get<LanSettings>() ?? new LanSettings();
        if (!settings.Enabled) return;

        LanPlan plan = LanPlan.Create(settings, LanAddressSelector.Select(adapters), machineName,
            builder.Configuration[$"{FreeSpace.Web.Configuration.FreeSpaceSettings.SectionName}:PublicBaseUrl"], builder.Configuration["AllowedHosts"]);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{FreeSpace.Web.Configuration.FreeSpaceSettings.SectionName}:PublicBaseUrl"] = plan.PublicBaseUrl,
            ["AllowedHosts"] = plan.AllowedHosts,
        });

        string certificatePath = settings.CertificatePath ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "lan-certificate.pfx");
        System.Security.Cryptography.X509Certificates.X509Certificate2 certificate;
        try
        {
            certificate = LanCertificate.LoadOrCreate(certificatePath, plan.CertificateDnsNames, plan.CertificateAddresses, clock.GetUtcNow());
        }
        catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new FreeSpace.Web.Hosting.StartupFailedException(
                $"Could not create or read the HTTPS certificate at {certificatePath}: {error.Message}\n  - Delete that file and start again, or set FreeSpace:Lan:CertificatePath to a folder you can write to.\n  - To run without local-network mode set FreeSpace:Lan:Enabled to false.", error);
        }
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenAnyIP(settings.HttpsPort, listen => listen.UseHttps(certificate)));
        builder.Services.AddSingleton(plan);
    }

    public static void Apply(WebApplicationBuilder builder, TimeProvider clock) => Apply(builder, LanAddressSelector.Discover(), Environment.MachineName, clock);
}
