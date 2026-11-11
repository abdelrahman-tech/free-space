using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FreeSpace.Web.Lan;

/// <summary>The concrete values LAN mode derives from the machine's network: what the QR codes say, which Host headers are accepted, what the certificate covers.</summary>
public sealed record LanPlan(string PublicBaseUrl, string AllowedHosts, bool HasNetworkAddress, IReadOnlyList<string> PhoneUrls,
    IReadOnlyList<string> CertificateDnsNames, IReadOnlyList<IPAddress> CertificateAddresses)
{
    /// <param name="configuredPublicBaseUrl">A value the operator set explicitly; it always wins.</param>
    /// <param name="configuredAllowedHosts">A value the operator set explicitly; it always wins.</param>
    public static LanPlan Create(LanSettings settings, LanAddresses addresses, string machineName, string? configuredPublicBaseUrl, string? configuredAllowedHosts)
    {
        addresses = WithPinnedAddress(addresses, settings.Address);
        string port = settings.HttpsPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        List<string> phoneUrls = addresses.All.Select(address => $"https://{address}:{port}").ToList();
        string baseUrl = !string.IsNullOrWhiteSpace(configuredPublicBaseUrl) ? configuredPublicBaseUrl : addresses.Primary is { } primary ? $"https://{primary}:{port}" : $"https://localhost:{port}";

        List<string> dnsNames = ["localhost"];
        // A computer name with spaces or odd characters is not a valid DNS name and would make the certificate unusable.
        string name = machineName.Trim().ToLowerInvariant();
        if (name.Length > 0 && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '-') && name != "localhost") dnsNames.Add(name);

        List<IPAddress> certificateAddresses = [IPAddress.Loopback, .. addresses.All];
        string allowedHosts = !string.IsNullOrWhiteSpace(configuredAllowedHosts)
            ? configuredAllowedHosts
            : string.Join(';', dnsNames.Concat(certificateAddresses.Select(address => address.ToString())));
        return new LanPlan(baseUrl, allowedHosts, addresses.Primary is not null, phoneUrls, dnsNames, certificateAddresses);
    }

    private static LanAddresses WithPinnedAddress(LanAddresses detected, string? pinnedText)
    {
        if (!IPAddress.TryParse(pinnedText?.Trim(), out IPAddress? pinned) || pinned.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return detected;
        return new LanAddresses(pinned, [pinned, .. detected.All.Where(address => !address.Equals(pinned))]);
    }
}

public static class LanBanner
{
    public static string Render(LanPlan plan, int httpsPort)
    {
        StringBuilder text = new();
        text.AppendLine().AppendLine("Free Space is running in local-network mode.").AppendLine();
        text.AppendLine($"  On this computer:  https://localhost:{httpsPort}");
        if (plan.HasNetworkAddress)
        {
            text.AppendLine($"  On phones (same Wi-Fi):  {plan.PhoneUrls[0]}");
            foreach (string other in plan.PhoneUrls.Skip(1)) text.AppendLine($"    or, if that does not load:  {other}");
        }
        else
        {
            text.AppendLine("  No network address was found, so only this computer can open the site. Connect to the Wi-Fi/LAN and restart.");
        }
        text.AppendLine().AppendLine("  The first visit on each device shows a certificate warning: the site makes its own certificate. Choose");
        text.AppendLine("  \"Advanced\" and then \"continue\" once. HTTPS is required because phones only allow the browser's crypto features on secure pages.");
        text.AppendLine().AppendLine("  If phones cannot connect, allow the port through Windows Firewall (run once, in an administrator PowerShell):");
        text.AppendLine($"    netsh advfirewall firewall add rule name=\"Free Space\" dir=in action=allow protocol=TCP localport={httpsPort}");
        text.AppendLine().AppendLine("  Press Ctrl+C to stop.");
        return text.ToString();
    }
}
