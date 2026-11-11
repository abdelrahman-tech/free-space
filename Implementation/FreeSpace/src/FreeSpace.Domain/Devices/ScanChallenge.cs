using System.Security.Cryptography;
using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Devices;

/// <summary>A short-lived, single-use random nonce that a device must sign when scanning a room QR code.</summary>
public sealed class ScanChallenge
{
    public const int MinimumNonceLength = 16;
    public const int MaximumNonceLength = 64;
    public const int GeneratedNonceLength = 32;
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromMinutes(5);

    private readonly byte[] _nonce;

    public ScanChallenge(Guid id, Guid deviceId, byte[] nonce, DateTimeOffset issuedAt, DateTimeOffset expiresAt, bool consumed)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        ArgumentNullException.ThrowIfNull(nonce);
        if (nonce.Length < MinimumNonceLength || nonce.Length > MaximumNonceLength)
            throw new DomainValidationException(nameof(nonce), $"nonce must be {MinimumNonceLength}-{MaximumNonceLength} bytes.");
        if (expiresAt <= issuedAt)
            throw new DomainValidationException(nameof(expiresAt), "expiresAt must be after issuedAt.");
        if (expiresAt - issuedAt > MaximumLifetime)
            throw new DomainValidationException(nameof(expiresAt), $"A challenge may live at most {MaximumLifetime.TotalMinutes:0} minutes.");

        _nonce = (byte[])nonce.Clone();
        IssuedAt = issuedAt;
        ExpiresAt = expiresAt;
        Consumed = consumed;
    }

    public Guid Id { get; }

    public Guid DeviceId { get; }

    public ReadOnlyMemory<byte> Nonce => _nonce;

    public DateTimeOffset IssuedAt { get; }

    public DateTimeOffset ExpiresAt { get; }

    public bool Consumed { get; private set; }

    /// <summary>Creates a challenge with a fresh 256-bit random nonce.</summary>
    public static ScanChallenge Issue(Guid deviceId, DateTimeOffset now, TimeSpan? lifetime = null)
    {
        TimeSpan effectiveLifetime = lifetime ?? DefaultLifetime;
        if (effectiveLifetime <= TimeSpan.Zero || effectiveLifetime > MaximumLifetime)
            throw new DomainValidationException(nameof(lifetime), $"lifetime must be greater than zero and at most {MaximumLifetime.TotalMinutes:0} minutes.");
        return new ScanChallenge(Guid.CreateVersion7(), deviceId, RandomNumberGenerator.GetBytes(GeneratedNonceLength), now, now + effectiveLifetime, consumed: false);
    }

    /// <summary>Usable only while not consumed and not past <see cref="ExpiresAt"/> (the expiry instant itself is still valid).</summary>
    public bool IsValid(DateTimeOffset now) => !Consumed && now <= ExpiresAt;

    /// <summary>Marks the challenge as used; a second call is a replay and throws.</summary>
    public void Consume()
    {
        if (Consumed) throw new InvalidStateException("This challenge has already been used.");
        Consumed = true;
    }
}
