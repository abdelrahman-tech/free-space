using System.Security.Cryptography;
using System.Text;
using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Users;

/// <summary>
/// Salted PBKDF2-HMAC-SHA256 password verifier. Never stores or exposes the plain password (NFR-2).
/// Storage format: <c>PBKDF2-SHA256$iterations$saltBase64$hashBase64</c>.
/// </summary>
public sealed class PasswordHash
{
    public const int DefaultIterations = 600_000;
    public const int MinimumIterations = 1_000;
    public const int MinimumPasswordLength = 8;
    public const int MaximumPasswordLength = 128;

    private const string SchemeName = "PBKDF2-SHA256";
    private const int SaltSizeInBytes = 16;
    private const int HashSizeInBytes = 32;

    private readonly byte[] _salt;
    private readonly byte[] _hash;

    private PasswordHash(int iterations, byte[] salt, byte[] hash)
    {
        Iterations = iterations;
        _salt = salt;
        _hash = hash;
    }

    public int Iterations { get; }

    /// <summary>
    /// False when the runtime cannot Unicode-normalise strings (for example <c>InvariantGlobalization=true</c> turns
    /// <see cref="string.Normalize(NormalizationForm)"/> into a silent no-op). Hosts should refuse to start in that state,
    /// otherwise the same password typed in composed and decomposed form would hash differently.
    /// </summary>
    public static bool IsUnicodeNormalizationAvailable { get; } = "e\u0301".Normalize(NormalizationForm.FormC).Length == 1;

    /// <summary>Hashes a new password after enforcing the length policy (8..128 characters).</summary>
    public static PasswordHash Create(string plainPassword, int iterations = DefaultIterations)
    {
        if (string.IsNullOrWhiteSpace(plainPassword) || plainPassword.Length < MinimumPasswordLength || plainPassword.Length > MaximumPasswordLength)
            throw new DomainValidationException(nameof(plainPassword),
                $"Password must be between {MinimumPasswordLength} and {MaximumPasswordLength} characters and not be blank.");
        Guard.InRange(iterations, MinimumIterations, int.MaxValue, nameof(iterations));

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSizeInBytes);
        return new PasswordHash(iterations, salt, Derive(plainPassword, salt, iterations));
    }

    /// <summary>Constant-time check of a candidate password; never throws for bad input.</summary>
    public bool Verify(string? plainPassword)
    {
        if (plainPassword is null || plainPassword.Length == 0 || plainPassword.Length > MaximumPasswordLength) return false;
        byte[] candidate = Derive(plainPassword, _salt, Iterations);
        return CryptographicOperations.FixedTimeEquals(candidate, _hash);
    }

    /// <summary>True when the stored iteration count is below the current target, so the hash should be upgraded on next login.</summary>
    public bool NeedsRehash(int targetIterations = DefaultIterations) => Iterations < targetIterations;

    /// <summary>Serialises to the persisted format.</summary>
    public string ToStorageString()
        => string.Join('$', SchemeName, Iterations.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBase64String(_salt), Convert.ToBase64String(_hash));

    public static bool TryParse(string? storedValue, out PasswordHash? passwordHash)
    {
        passwordHash = null;
        if (string.IsNullOrWhiteSpace(storedValue)) return false;

        string[] parts = storedValue.Split('$');
        if (parts.Length != 4 || parts[0] != SchemeName) return false;
        if (!int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int iterations)
            || iterations < MinimumIterations) return false;

        try
        {
            byte[] salt = Convert.FromBase64String(parts[2]);
            byte[] hash = Convert.FromBase64String(parts[3]);
            if (salt.Length != SaltSizeInBytes || hash.Length != HashSizeInBytes) return false;
            passwordHash = new PasswordHash(iterations, salt, hash);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static PasswordHash Parse(string? storedValue)
        => TryParse(storedValue, out PasswordHash? parsed) && parsed is not null
            ? parsed
            : throw new DomainValidationException(nameof(storedValue), "Stored password hash is malformed.");

    private static byte[] Derive(string plainPassword, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(plainPassword.Normalize(NormalizationForm.FormC)), salt,
            iterations, HashAlgorithmName.SHA256, HashSizeInBytes);
}
