namespace FreeSpace.Web.Lan;

/// <summary>Bound from <c>FreeSpace:Lan</c>. Turns the site into something phones on the same Wi-Fi can open.</summary>
public sealed class LanSettings
{
    /// <summary>Listen on every network adapter over HTTPS with a self-signed certificate, and derive the QR base URL from the machine's address.</summary>
    public bool Enabled { get; init; }

    public int HttpsPort { get; init; } = 5443;

    /// <summary>Where the self-signed certificate is kept between runs. Defaults to <c>data/lan-certificate.pfx</c> under the current directory.</summary>
    public string? CertificatePath { get; init; }

    /// <summary>
    /// Pin the address printed into QR codes and shown to phones, instead of picking one automatically. Use it when the computer has several
    /// networks (for example a Windows mobile hotspot, which is always 192.168.137.1) or when the router hands out a changing address.
    /// </summary>
    public string? Address { get; init; }
}
