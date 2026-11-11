using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Devices;

/// <summary>
/// A phone/browser enrolled by an instructor and identified by an ECDSA P-256 public key (replaces MAC verification).
/// The matching private key never leaves the device; scans are authenticated by a signature over a server challenge.
/// </summary>
public sealed partial class Device
{
    public const string SupportedKeyAlgorithm = "ECDSA_P256";
    public const int MaximumLabelLength = 100;
    public const int MaximumPublicKeyLength = 400;

    private const string NistP256Oid = "1.2.840.10045.3.1.7";

    public Device(
        Guid id,
        Guid instructorId,
        string? label,
        string publicKey,
        string keyAlgorithm,
        string keyFingerprint,
        bool attestationVerified,
        DeviceStatus status,
        DateTimeOffset enrolledAt,
        DateTimeOffset? approvedAt)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        InstructorId = Guard.NotEmpty(instructorId, nameof(instructorId));
        Label = Guard.OptionalText(label, nameof(label), MaximumLabelLength);

        if (keyAlgorithm != SupportedKeyAlgorithm)
            throw new DomainValidationException(nameof(keyAlgorithm), $"keyAlgorithm must be {SupportedKeyAlgorithm}.");
        KeyAlgorithm = keyAlgorithm;

        byte[] keyBytes = DecodePublicKey(publicKey);
        PublicKey = Convert.ToBase64String(keyBytes);
        string expectedFingerprint = Convert.ToHexStringLower(SHA256.HashData(keyBytes));
        if (!string.Equals(keyFingerprint, expectedFingerprint, StringComparison.Ordinal))
            throw new DomainValidationException(nameof(keyFingerprint), "keyFingerprint does not match the public key.");
        KeyFingerprint = expectedFingerprint;

        if (!Enum.IsDefined(status))
            throw new DomainValidationException(nameof(status), "status is not a known device status.");
        if (status == DeviceStatus.Approved && approvedAt is null)
            throw new DomainValidationException(nameof(approvedAt), "An approved device must have an approval time.");
        if (status == DeviceStatus.Pending && approvedAt is not null)
            throw new DomainValidationException(nameof(approvedAt), "A pending device cannot have an approval time.");

        AttestationVerified = attestationVerified;
        Status = status;
        EnrolledAt = enrolledAt;
        ApprovedAt = approvedAt;
    }

    public Guid Id { get; }

    public Guid InstructorId { get; }

    public string? Label { get; }

    /// <summary>Base64 of the DER SubjectPublicKeyInfo (what WebCrypto <c>exportKey("spki")</c> returns).</summary>
    public string PublicKey { get; }

    public string KeyAlgorithm { get; }

    /// <summary>Lower-case hex SHA-256 of the DER public key; unique per enrolled key.</summary>
    public string KeyFingerprint { get; }

    /// <summary>True when platform attestation (Android/iOS) proved the key lives in hardware.</summary>
    public bool AttestationVerified { get; }

    public DeviceStatus Status { get; private set; }

    public DateTimeOffset EnrolledAt { get; }

    public DateTimeOffset? ApprovedAt { get; private set; }

    /// <summary>Creates a new device in the <see cref="DeviceStatus.Pending"/> state after validating the public key.</summary>
    public static Device Enroll(Guid instructorId, string? label, string publicKeyBase64, bool attestationVerified, DateTimeOffset now)
    {
        string fingerprint = ComputeFingerprint(publicKeyBase64);
        return new Device(Guid.CreateVersion7(), instructorId, label, publicKeyBase64, SupportedKeyAlgorithm, fingerprint,
            attestationVerified, DeviceStatus.Pending, now, approvedAt: null);
    }

    /// <summary>Validates the key (valid SPKI, P-256 curve) and returns the lower-case hex SHA-256 of its DER bytes.</summary>
    public static string ComputeFingerprint(string publicKeyBase64)
        => Convert.ToHexStringLower(SHA256.HashData(DecodePublicKey(publicKeyBase64)));

    /// <summary>Pending → Approved. Re-approving an approved device is a no-op; a revoked device can never be approved.</summary>
    public void Approve(DateTimeOffset now)
    {
        switch (Status)
        {
            case DeviceStatus.Revoked:
                throw new InvalidStateException("A revoked device cannot be approved.");
            case DeviceStatus.Approved:
                return;
            default:
                Status = DeviceStatus.Approved;
                ApprovedAt = now;
                break;
        }
    }

    /// <summary>Any state → Revoked (idempotent). The approval timestamp is kept for audit.</summary>
    public void Revoke() => Status = DeviceStatus.Revoked;

    public bool IsUsable() => Status == DeviceStatus.Approved;

    /// <summary>
    /// Verifies an ECDSA-SHA256 signature in IEEE P1363 format (r‖s, 64 bytes — the WebCrypto output format).
    /// Returns false for any malformed input instead of throwing. Authorisation is separate: see <see cref="IsUsable"/>.
    /// </summary>
    public bool VerifySignature(byte[]? data, byte[]? signature)
    {
        if (data is null || signature is null || signature.Length != 64) return false;
        try
        {
            using ECDsa publicKey = ECDsa.Create();
            publicKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
            return publicKey.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static byte[] DecodePublicKey(string? publicKeyBase64)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64))
            throw new DomainValidationException("publicKey", "publicKey is required.");
        string trimmed = publicKeyBase64.Trim();
        if (trimmed.Length > MaximumPublicKeyLength)
            throw new DomainValidationException("publicKey", $"publicKey must be at most {MaximumPublicKeyLength} characters.");
        if (!Base64Pattern().IsMatch(trimmed))
            throw new DomainValidationException("publicKey", "publicKey must be standard base64.");

        byte[] keyBytes;
        try { keyBytes = Convert.FromBase64String(trimmed); }
        catch (FormatException) { throw new DomainValidationException("publicKey", "publicKey must be standard base64."); }

        try
        {
            using ECDsa parsed = ECDsa.Create();
            parsed.ImportSubjectPublicKeyInfo(keyBytes, out int bytesRead);
            if (bytesRead != keyBytes.Length)
                throw new DomainValidationException("publicKey", "publicKey contains trailing data.");
            if (parsed.ExportParameters(false).Curve.Oid.Value != NistP256Oid)
                throw new DomainValidationException("publicKey", "publicKey must be on the NIST P-256 curve.");
        }
        catch (CryptographicException)
        {
            throw new DomainValidationException("publicKey", "publicKey is not a valid SubjectPublicKeyInfo.");
        }
        return keyBytes;
    }

    [GeneratedRegex("^[A-Za-z0-9+/]+={0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Base64Pattern();
}
