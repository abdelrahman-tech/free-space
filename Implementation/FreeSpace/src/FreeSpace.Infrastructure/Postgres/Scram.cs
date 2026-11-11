using System.Security.Cryptography;
using System.Text;

namespace FreeSpace.Infrastructure.Postgres;

/// <summary>
/// Client side of SCRAM-SHA-256 (RFC 5802 / RFC 7677) without channel binding, the only password method this client speaks
/// (cleartext and MD5 are refused). One instance performs one authentication exchange.
/// </summary>
internal sealed class ScramSha256Client
{
    public const int MinimumIterations = 4096;
    public const int MaximumIterations = 10_000_000;
    private const string ChannelBindingHeader = "n,,";

    private readonly byte[] _password;
    private readonly string _clientNonce;
    private readonly string _clientFirstBare;
    private byte[]? _expectedServerSignature;

    /// <param name="password">Normalised with NFKC when it contains non-ASCII characters (a simplification of SASLprep).</param>
    /// <param name="clientNonce">Only tests pass this; production generates 18 random bytes.</param>
    /// <param name="username">PostgreSQL ignores it in favour of the startup message, so it is empty by default.</param>
    public ScramSha256Client(string password, string? clientNonce = null, string username = "")
    {
        ArgumentNullException.ThrowIfNull(password);
        bool isAscii = password.All(character => character < 0x80);
        _password = Encoding.UTF8.GetBytes(isAscii ? password : password.Normalize(NormalizationForm.FormKC));
        _clientNonce = clientNonce ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        if (_clientNonce.Length == 0 || _clientNonce.Any(character => character is ',' or '\0' || character < '!' || character > '~'))
            throw new ArgumentException("The nonce must be printable ASCII without commas.", nameof(clientNonce));
        _clientFirstBare = $"n={username.Replace("=", "=3D", StringComparison.Ordinal).Replace(",", "=2C", StringComparison.Ordinal)},r={_clientNonce}";
    }

    public string ClientFirstMessage => ChannelBindingHeader + _clientFirstBare;

    /// <summary>Consumes the server-first-message and returns the client-final-message that carries the proof.</summary>
    public string CreateClientFinalMessage(string serverFirstMessage)
    {
        Dictionary<char, string> attributes = ParseAttributes(serverFirstMessage);
        if (attributes.ContainsKey('m')) throw new PgProtocolException("The server demanded an unsupported SCRAM extension.");
        string combinedNonce = Required(attributes, 'r');
        if (!combinedNonce.StartsWith(_clientNonce, StringComparison.Ordinal) || combinedNonce.Length == _clientNonce.Length)
            throw new PgProtocolException("The server nonce does not extend the client nonce (possible replay or man-in-the-middle).");
        byte[] salt = DecodeBase64(Required(attributes, 's'), "salt");
        if (!int.TryParse(Required(attributes, 'i'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int iterations)
            || iterations < MinimumIterations || iterations > MaximumIterations)
            throw new PgProtocolException($"The server asked for an unacceptable SCRAM iteration count (accepted: {MinimumIterations}..{MaximumIterations}).");

        byte[] saltedPassword = Rfc2898DeriveBytes.Pbkdf2(_password, salt, iterations, HashAlgorithmName.SHA256, 32);
        byte[] clientKey = HMACSHA256.HashData(saltedPassword, "Client Key"u8);
        byte[] storedKey = SHA256.HashData(clientKey);
        string clientFinalWithoutProof = $"c={Convert.ToBase64String(Encoding.ASCII.GetBytes(ChannelBindingHeader))},r={combinedNonce}";
        byte[] authMessage = Encoding.UTF8.GetBytes($"{_clientFirstBare},{serverFirstMessage},{clientFinalWithoutProof}");

        byte[] clientSignature = HMACSHA256.HashData(storedKey, authMessage);
        byte[] clientProof = new byte[clientKey.Length];
        for (int index = 0; index < clientProof.Length; index++) clientProof[index] = (byte)(clientKey[index] ^ clientSignature[index]);

        byte[] serverKey = HMACSHA256.HashData(saltedPassword, "Server Key"u8);
        _expectedServerSignature = HMACSHA256.HashData(serverKey, authMessage);
        return $"{clientFinalWithoutProof},p={Convert.ToBase64String(clientProof)}";
    }

    /// <summary>Checks the server-final-message, proving the server also knows the password verifier.</summary>
    public void VerifyServerFinalMessage(string serverFinalMessage)
    {
        if (_expectedServerSignature is null) throw new InvalidOperationException("The client-final message has not been created yet.");
        Dictionary<char, string> attributes = ParseAttributes(serverFinalMessage);
        if (attributes.TryGetValue('e', out string? serverError)) throw new PgProtocolException($"The server rejected the SCRAM exchange: {serverError}.");
        byte[] received = DecodeBase64(Required(attributes, 'v'), "server signature");
        if (!CryptographicOperations.FixedTimeEquals(received, _expectedServerSignature))
            throw new PgProtocolException("The server signature is wrong: the server does not know the password (possible impostor).");
    }

    private static Dictionary<char, string> ParseAttributes(string message)
    {
        Dictionary<char, string> attributes = [];
        foreach (string part in message.Split(','))
        {
            if (part.Length < 2 || part[1] != '=') throw new PgProtocolException("A SCRAM message is malformed.");
            attributes[part[0]] = part[2..];
        }
        return attributes;
    }

    private static string Required(Dictionary<char, string> attributes, char key)
        => attributes.TryGetValue(key, out string? value) && value.Length > 0 ? value : throw new PgProtocolException($"A SCRAM message lacks the '{key}' attribute.");

    private static byte[] DecodeBase64(string text, string what)
    {
        try { return Convert.FromBase64String(text); }
        catch (FormatException error) { throw new PgProtocolException($"The SCRAM {what} is not valid base64.", error); }
    }
}
