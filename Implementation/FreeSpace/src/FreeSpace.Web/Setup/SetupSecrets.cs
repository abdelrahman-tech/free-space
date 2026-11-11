using System.Security.Cryptography;

namespace FreeSpace.Web.Setup;

/// <summary>Cryptographically random secrets for a fresh installation.</summary>
public static class SetupSecrets
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";   // no look-alike characters (0/O, 1/l/I)

    public static string RandomToken(int length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        return string.Create(length, 0, static (span, _) =>
        {
            for (int index = 0; index < span.Length; index++) span[index] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        });
    }

    /// <summary>A typeable first-administrator password such as <c>Kp7mQ-xW4tRb-Hn3Zs</c>; always has an upper-case letter, a lower-case letter and a digit.</summary>
    public static string AdminPassword()
    {
        while (true)
        {
            string candidate = $"{RandomToken(6)}-{RandomToken(6)}-{RandomToken(6)}";
            if (candidate.Any(char.IsUpper) && candidate.Any(char.IsLower) && candidate.Any(char.IsDigit)) return candidate;
        }
    }

    public static string SigningKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
}
