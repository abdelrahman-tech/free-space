using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Qr;

namespace FreeSpace.Domain.Rooms;

/// <summary>The QR code on a room's door. Scanning it opens <c>{baseUrl}/scan.html?t={token}</c>. Owned by its room (composition 1:1).</summary>
public sealed partial class QRCode
{
    public const int TokenByteLength = 32;
    public const int MaximumTokenLength = 64;
    public const int MaximumPayloadLength = 500;
    public const string ScanPagePath = "/scan.html";

    public QRCode(Guid id, Guid roomId, string token, string payload, DateTimeOffset generatedAt, bool isActive)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        RoomId = Guard.NotEmpty(roomId, nameof(roomId));
        Token = Guard.Matches(Guard.RequiredText(token, nameof(token), MaximumTokenLength), TokenPattern(), nameof(token),
            "must be 16-64 URL-safe characters");
        Payload = Guard.RequiredText(payload, nameof(payload), MaximumPayloadLength);
        GeneratedAt = generatedAt;
        IsActive = isActive;
    }

    public Guid Id { get; }

    public Guid RoomId { get; }

    /// <summary>Opaque random secret (URL-safe base64 of 32 random bytes).</summary>
    public string Token { get; private set; }

    /// <summary>The exact URL encoded in the printed QR image.</summary>
    public string Payload { get; private set; }

    public DateTimeOffset GeneratedAt { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>Creates a new active QR code with a fresh random token for <paramref name="roomId"/>.</summary>
    public static QRCode Generate(Guid roomId, string baseUrl, DateTimeOffset now)
    {
        string token = NewToken();
        return new QRCode(Guid.CreateVersion7(), roomId, token, BuildPayload(baseUrl, token), now, isActive: true);
    }

    /// <summary>Replaces the token (invalidating the printed code), reactivates the QR code and stamps the time.</summary>
    public void Regenerate(string baseUrl, DateTimeOffset now)
    {
        string token = NewToken();
        string payload = BuildPayload(baseUrl, token);
        Token = token;
        Payload = payload;
        GeneratedAt = now;
        IsActive = true;
    }

    public void Deactivate() => IsActive = false;

    /// <summary>Constant-time token comparison; an inactive QR code matches nothing.</summary>
    public bool Matches(string? scannedToken)
    {
        if (!IsActive || string.IsNullOrEmpty(scannedToken)) return false;
        byte[] expected = System.Text.Encoding.UTF8.GetBytes(Token);
        byte[] actual = System.Text.Encoding.UTF8.GetBytes(scannedToken);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>Renders the QR code as a self-contained SVG document (printable, scalable).</summary>
    public string ToImage() => QrSvgRenderer.Render(QrEncoder.Encode(Payload, QrErrorCorrection.Medium));

    private static string NewToken()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(TokenByteLength)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Validates the public base URL of the site (absolute http(s), no credentials, query or fragment) and returns it trimmed
    /// and without a trailing slash, ready to have <see cref="ScanPagePath"/> appended.
    /// </summary>
    public static string NormalizeBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)
            || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new DomainValidationException(nameof(baseUrl), "baseUrl must be an absolute http(s) URL without credentials, query or fragment.");
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    private static string BuildPayload(string baseUrl, string token) => $"{NormalizeBaseUrl(baseUrl)}{ScanPagePath}?t={token}";

    [GeneratedRegex("^[A-Za-z0-9_-]{16,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();
}
