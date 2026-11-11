using System.Buffers.Binary;
using System.Security.Cryptography;
using FreeSpace.Domain.Common;

namespace FreeSpace.Application.Security;

public sealed record SessionTokenClaims(Guid UserId, Guid TokenId, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

public interface ISessionTokenService
{
    string Issue(Guid userId, DateTimeOffset now, TimeSpan lifetime);

    /// <summary>Claims of a genuine, unexpired token; null for anything else. Never throws.</summary>
    SessionTokenClaims? Validate(string? token, DateTimeOffset now);
}

/// <summary>
/// Stateless signed session token: <c>base64url(payload) "." base64url(HMAC-SHA256(payload))</c>, payload =
/// version(1) ‖ userId(16) ‖ tokenId(16) ‖ issuedAt unix milliseconds(8, big-endian) ‖ expiresAt unix milliseconds(8).
/// </summary>
public sealed class HmacSessionTokenService : ISessionTokenService
{
    public const int MinimumKeyLength = 32;
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromHours(24);

    private const byte FormatVersion = 1;
    private const int PayloadLength = 1 + 16 + 16 + 8 + 8;

    private readonly byte[] _key;

    public HmacSessionTokenService(byte[] secretKey)
    {
        ArgumentNullException.ThrowIfNull(secretKey);
        if (secretKey.Length < MinimumKeyLength)
            throw new DomainValidationException(nameof(secretKey), $"The signing key must be at least {MinimumKeyLength} bytes.");
        _key = (byte[])secretKey.Clone();
    }

    public string Issue(Guid userId, DateTimeOffset now, TimeSpan lifetime)
    {
        Guard.NotEmpty(userId, nameof(userId));
        if (lifetime <= TimeSpan.Zero || lifetime > MaximumLifetime)
            throw new DomainValidationException(nameof(lifetime), $"lifetime must be greater than zero and at most {MaximumLifetime.TotalHours:0} hours.");

        byte[] payload = new byte[PayloadLength];
        payload[0] = FormatVersion;
        userId.TryWriteBytes(payload.AsSpan(1, 16), bigEndian: true, out _);
        Guid.CreateVersion7().TryWriteBytes(payload.AsSpan(17, 16), bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(33, 8), now.ToUnixTimeMilliseconds());
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(41, 8), (now + lifetime).ToUnixTimeMilliseconds());
        return $"{Base64Url(payload)}.{Base64Url(HMACSHA256.HashData(_key, payload))}";
    }

    public SessionTokenClaims? Validate(string? token, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 256) return null;
        int separator = token.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator != token.LastIndexOf('.')) return null;

        byte[]? payload = FromBase64Url(token[..separator]);
        byte[]? signature = FromBase64Url(token[(separator + 1)..]);
        if (payload is null || signature is null || payload.Length != PayloadLength) return null;
        if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(_key, payload), signature)) return null;
        if (payload[0] != FormatVersion) return null;

        DateTimeOffset issuedAt = DateTimeOffset.FromUnixTimeMilliseconds(BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(33, 8)));
        DateTimeOffset expiresAt = DateTimeOffset.FromUnixTimeMilliseconds(BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(41, 8)));
        if (now >= expiresAt) return null; // valid strictly before the expiry instant

        return new SessionTokenClaims(new Guid(payload.AsSpan(1, 16), bigEndian: true), new Guid(payload.AsSpan(17, 16), bigEndian: true), issuedAt, expiresAt);
    }

    private static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Strict decoder: only the exact output of <see cref="Base64Url"/> is accepted. <see cref="Convert.FromBase64String(string)"/> alone
    /// also tolerates whitespace, explicit padding, the standard alphabet and non-zero padding bits, which would give one token many
    /// spellings; re-encoding and comparing closes all of those.
    /// </summary>
    private static byte[]? FromBase64Url(string text)
    {
        if (text.Length == 0) return null;
        string padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        byte[] decoded;
        try { decoded = Convert.FromBase64String(padded); }
        catch (FormatException) { return null; }
        return string.Equals(Base64Url(decoded), text, StringComparison.Ordinal) ? decoded : null;
    }
}
