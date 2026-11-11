using System.Globalization;
using System.Text;
using FreeSpace.Domain.Common;

namespace FreeSpace.Infrastructure.Postgres;

public enum PgSslMode
{
    /// <summary>Plain TCP. The default only for loopback hosts; for any other host it must be chosen explicitly.</summary>
    Disable,

    /// <summary>TLS is mandatory; the connection fails if the server does not offer it.</summary>
    Require,
}

/// <summary>
/// Parsed form of a connection string such as
/// <c>Host=db;Port=5432;Database=freespace;Username=app;Password=secret;Ssl Mode=Require;Maximum Pool Size=20</c>.
/// Keys are case-insensitive and ignore spaces and underscores; values may be quoted with <c>'</c> or <c>"</c>.
/// </summary>
public sealed record PgConnectionSettings
{
    public const int DefaultPort = 5432;
    public const int DefaultMaximumPoolSize = 20;

    public required string Host { get; init; }

    public int Port { get; init; } = DefaultPort;

    public required string Database { get; init; }

    public required string Username { get; init; }

    public required string Password { get; init; }

    /// <summary>
    /// When not set explicitly: <see cref="PgSslMode.Disable"/> for a loopback host (the traffic never leaves the machine) and
    /// <see cref="PgSslMode.Require"/> for everything else, so credentials and data are encrypted unless the operator opts out.
    /// </summary>
    public PgSslMode SslMode
    {
        get => _sslMode ?? (IsLoopbackHost(Host) ? PgSslMode.Disable : PgSslMode.Require);
        init => _sslMode = value;
    }

    private readonly PgSslMode? _sslMode;

    /// <summary>Skips certificate validation. For self-signed development servers only.</summary>
    public bool TrustServerCertificate { get; init; }

    public int MaximumPoolSize { get; init; } = DefaultMaximumPoolSize;

    public TimeSpan ConnectionTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Idle connections older than this are closed instead of reused (PgBouncer and firewalls drop silent ones).</summary>
    public TimeSpan ConnectionIdleLifetime { get; init; } = TimeSpan.FromMinutes(5);

    public string ApplicationName { get; init; } = "FreeSpace";

    /// <summary>Upper bound on rows buffered for one query, so a runaway SELECT cannot exhaust memory.</summary>
    public int MaximumRows { get; init; } = 100_000;

    public static PgConnectionSettings Parse(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new DomainValidationException(nameof(connectionString), "The connection string is empty.");

        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach ((string rawKey, string value) in Tokenize(connectionString))
        {
            string key = NormalizeKey(rawKey);
            if (!values.TryAdd(key, value))
                throw new DomainValidationException(nameof(connectionString), $"The connection string sets '{rawKey}' twice.");
        }

        string Required(string key, string displayName)
            => values.Remove(key, out string? value) && value.Length > 0
                ? value
                : throw new DomainValidationException(nameof(connectionString), $"The connection string needs {displayName}.");

        string host = Required("host", "Host");
        string database = Required("database", "Database");
        string username = Required("username", "Username");
        string password = Required("password", "Password");

        // Stays unset when the string does not say, so the host-dependent default applies.
        PgSslMode? explicitSslMode = values.ContainsKey("sslmode") ? TakeEnum(values, "sslmode", PgSslMode.Disable) : null;

        PgConnectionSettings settings = new()
        {
            Host = host,
            Database = database,
            Username = username,
            Password = password,
            Port = TakeInt(values, "port", DefaultPort, 1, 65535),
            TrustServerCertificate = TakeBool(values, "trustservercertificate", false),
            MaximumPoolSize = TakeInt(values, "maximumpoolsize", DefaultMaximumPoolSize, 1, 1000),
            ConnectionTimeout = TimeSpan.FromSeconds(TakeInt(values, "connectiontimeout", 15, 1, 3600)),
            CommandTimeout = TimeSpan.FromSeconds(TakeInt(values, "commandtimeout", 30, 1, 86_400)),
            ConnectionIdleLifetime = TimeSpan.FromSeconds(TakeInt(values, "connectionidlelifetime", 300, 1, 86_400)),
            MaximumRows = TakeInt(values, "maximumrows", 100_000, 1, 10_000_000),
            ApplicationName = values.Remove("applicationname", out string? application) && application.Length > 0 ? application : "FreeSpace",
        };

        if (explicitSslMode is { } sslMode) settings = settings with { SslMode = sslMode };

        if (values.Count > 0)
            throw new DomainValidationException(nameof(connectionString), $"Unknown connection string option '{values.Keys.First()}'.");
        if (settings.ApplicationName.Length > 63 || settings.ApplicationName.Contains('\0'))
            throw new DomainValidationException(nameof(connectionString), "Application Name must be at most 63 characters.");
        return settings;
    }

    /// <summary>True for <c>localhost</c> and any loopback address (127.0.0.0/8, ::1), whose traffic never leaves this machine.</summary>
    public static bool IsLoopbackHost(string host)
    {
        string trimmed = (host ?? string.Empty).Trim().Trim('[', ']');
        return trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || (System.Net.IPAddress.TryParse(trimmed, out System.Net.IPAddress? address) && System.Net.IPAddress.IsLoopback(address));
    }

    /// <summary>A copy of the settings that is safe to log (the password is replaced).</summary>
    public override string ToString()
        => $"Host={Host};Port={Port};Database={Database};Username={Username};Password=***;Ssl Mode={SslMode}";

    private static string NormalizeKey(string rawKey)
    {
        string compact = rawKey.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return compact switch
        {
            "server" => "host",
            "dbname" => "database",
            "user" or "userid" or "uid" => "username",
            "pwd" => "password",
            "timeout" => "connectiontimeout",
            _ => compact,
        };
    }

    private static int TakeInt(Dictionary<string, string> values, string key, int fallback, int minimum, int maximum)
    {
        if (!values.Remove(key, out string? text)) return fallback;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || parsed < minimum || parsed > maximum)
            throw new DomainValidationException("connectionString", $"'{key}' must be a whole number between {minimum} and {maximum}.");
        return parsed;
    }

    private static bool TakeBool(Dictionary<string, string> values, string key, bool fallback)
    {
        if (!values.Remove(key, out string? text)) return fallback;
        return text.ToLowerInvariant() switch
        {
            "true" or "yes" or "1" => true,
            "false" or "no" or "0" => false,
            _ => throw new DomainValidationException("connectionString", $"'{key}' must be true or false."),
        };
    }

    private static TEnum TakeEnum<TEnum>(Dictionary<string, string> values, string key, TEnum fallback) where TEnum : struct, Enum
    {
        if (!values.Remove(key, out string? text)) return fallback;
        return Enum.TryParse(text, ignoreCase: true, out TEnum parsed) && Enum.IsDefined(parsed) && !int.TryParse(text, out _)
            ? parsed
            : throw new DomainValidationException("connectionString", $"'{key}' has an unknown value '{text}'.");
    }

    /// <summary>Splits <c>key=value;key=value</c> honouring quotes; a quote is escaped by doubling it.</summary>
    private static IEnumerable<(string Key, string Value)> Tokenize(string text)
    {
        int position = 0;
        while (position < text.Length)
        {
            while (position < text.Length && (text[position] == ';' || char.IsWhiteSpace(text[position]))) position++;
            if (position >= text.Length) yield break;

            int equals = text.IndexOf('=', position);
            int nextSemicolon = text.IndexOf(';', position);
            if (equals < 0 || (nextSemicolon >= 0 && nextSemicolon < equals))
                throw new DomainValidationException("connectionString", "Every connection string option must look like key=value.");
            string key = text[position..equals].Trim();
            if (key.Length == 0)
                throw new DomainValidationException("connectionString", "A connection string option has an empty name.");
            position = equals + 1;

            while (position < text.Length && text[position] == ' ') position++;
            StringBuilder value = new();
            if (position < text.Length && text[position] is '\'' or '"')
            {
                char quote = text[position++];
                bool closed = false;
                while (position < text.Length)
                {
                    char current = text[position++];
                    if (current == quote)
                    {
                        if (position < text.Length && text[position] == quote) { value.Append(quote); position++; continue; }
                        closed = true;
                        break;
                    }
                    value.Append(current);
                }
                if (!closed) throw new DomainValidationException("connectionString", $"The quoted value of '{key}' is not closed.");
                while (position < text.Length && text[position] == ' ') position++;
                if (position < text.Length && text[position] != ';')
                    throw new DomainValidationException("connectionString", $"Unexpected text after the quoted value of '{key}'.");
                yield return (key, value.ToString());
            }
            else
            {
                int end = text.IndexOf(';', position);
                if (end < 0) end = text.Length;
                yield return (key, text[position..end].Trim());
                position = end;
            }
        }
    }
}
