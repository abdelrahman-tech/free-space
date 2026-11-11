using System.Security.Cryptography;
using FreeSpace.Application.Security;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;

namespace FreeSpace.Web.Configuration;

/// <summary>Everything that varies per deployment. Bound from the <c>FreeSpace</c> configuration section (appsettings, environment, command line).</summary>
public sealed class FreeSpaceSettings
{
    public const string SectionName = "FreeSpace";

    /// <summary>Npgsql-style PostgreSQL connection string. Required.</summary>
    public string? ConnectionString { get; init; }

    /// <summary>
    /// Base64 HMAC key (at least 32 bytes) that signs session tokens. Required outside Development; in Development a random
    /// per-process key is generated, which signs everybody out on restart.
    /// </summary>
    public string? SessionSigningKey { get; init; }

    /// <summary>Public origin of the site, embedded in printed QR codes, e.g. <c>https://freespace.college.edu</c>. Required.</summary>
    public string? PublicBaseUrl { get; init; }

    public string TimeZoneId { get; init; } = "Africa/Cairo";

    public int SessionHours { get; init; } = 8;

    /// <summary>PBKDF2-HMAC-SHA256 iterations for new password hashes. Defaults to the OWASP recommendation (600 000); older hashes are upgraded at sign-in.</summary>
    public int PasswordIterations { get; init; } = FreeSpace.Domain.Users.PasswordHash.DefaultIterations;

    public int AutoCheckoutIntervalSeconds { get; init; } = 30;

    /// <summary>Sign-in attempts allowed per client address per minute (on top of the per-username lockout).</summary>
    public int LoginRequestsPerMinute { get; init; } = 20;

    /// <summary>
    /// Failed sign-ins for one username, summed over every client address, that trigger a short account-wide lock (a distributed
    /// guessing campaign). Far above the per-client limit of 5, so one attacker cannot lock a real user out alone.
    /// </summary>
    public int AccountLockoutFailures { get; init; } = 50;

    /// <summary>All API requests allowed per client address per minute.</summary>
    public int ApiRequestsPerMinute { get; init; } = 600;

    /// <summary>Maximum simultaneously open live-status (SSE) streams.</summary>
    public int MaximumLiveStreams { get; init; } = 500;

    /// <summary>How often an open live stream re-verifies its session (and sends a keep-alive). A signed-out, deactivated or expired viewer loses the stream within this time.</summary>
    public int LiveStreamRecheckSeconds { get; init; } = 15;

    /// <summary>When true the session cookie is only ever sent over HTTPS. Turn off only for plain-HTTP development.</summary>
    public bool SecureCookies { get; init; } = true;

    /// <summary>Honour X-Forwarded-For / X-Forwarded-Proto from a trusted reverse proxy (TLS termination).</summary>
    public bool TrustForwardedHeaders { get; init; }

    public BootstrapSettings Bootstrap { get; init; } = new();

    /// <summary>Local-network (WLAN) mode: HTTPS on every adapter so phones can reach the site.</summary>
    public FreeSpace.Web.Lan.LanSettings Lan { get; init; } = new();

    public sealed class BootstrapSettings
    {
        /// <summary>When no account exists yet, an administrator with these credentials is created at startup.</summary>
        public string? AdminUsername { get; init; }

        public string? AdminPassword { get; init; }

        public string AdminFullName { get; init; } = "System Administrator";
    }

    /// <summary>
    /// Outside Development the site must name the hostnames it answers to. ASP.NET Core's host filtering treats a missing, empty or
    /// <c>*</c> value as "any Host header", which enables Host-header poisoning (OWASP A02 Security Misconfiguration).
    /// </summary>
    public static void ValidateAllowedHosts(string? allowedHosts, bool isDevelopment)
    {
        if (isDevelopment) return;
        string[] names = (allowedHosts ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool matchesAnyHost = names.Length == 0 || names.Any(name => name == "*" || name.StartsWith("*:", StringComparison.Ordinal));
        if (matchesAnyHost)
            throw new DomainValidationException("AllowedHosts",
                "AllowedHosts must list the hostnames this site answers to, separated by semicolons (for example 'freespace.college.edu'). '*' or an empty value is only allowed in Development.");
    }

    /// <summary>Validates the values and returns the decoded signing key. Throws <see cref="DomainValidationException"/> with the setting's name.</summary>
    public byte[] Validate(bool isDevelopment)
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
            throw new DomainValidationException(nameof(ConnectionString), "FreeSpace:ConnectionString is required.");
        if (string.IsNullOrWhiteSpace(PublicBaseUrl))
            throw new DomainValidationException(nameof(PublicBaseUrl), "FreeSpace:PublicBaseUrl is required (it is printed into the QR codes).");
        try { QRCode.NormalizeBaseUrl(PublicBaseUrl); }
        catch (DomainValidationException)
        {
            // Without this check a bad value only surfaces when an administrator creates the first room, as a 400 blaming the request.
            throw new DomainValidationException(nameof(PublicBaseUrl), "FreeSpace:PublicBaseUrl must be an absolute http(s) URL without credentials, query or fragment, e.g. https://freespace.college.edu.");
        }
        try { TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            // Without this check the first usage report would fail with a 500.
            throw new DomainValidationException(nameof(TimeZoneId), $"FreeSpace:TimeZoneId '{TimeZoneId}' is not a known IANA time zone (e.g. Africa/Cairo).");
        }
        if (SessionHours is < 1 or > 24)
            throw new DomainValidationException(nameof(SessionHours), "FreeSpace:SessionHours must be between 1 and 24.");
        if (PasswordIterations < FreeSpace.Domain.Users.PasswordHash.MinimumIterations)
            throw new DomainValidationException(nameof(PasswordIterations), $"FreeSpace:PasswordIterations must be at least {FreeSpace.Domain.Users.PasswordHash.MinimumIterations}.");
        if (AutoCheckoutIntervalSeconds is < 1 or > 3600)
            throw new DomainValidationException(nameof(AutoCheckoutIntervalSeconds), "FreeSpace:AutoCheckoutIntervalSeconds must be between 1 and 3600.");
        if (LoginRequestsPerMinute < 1 || ApiRequestsPerMinute < 1 || MaximumLiveStreams < 1)
            throw new DomainValidationException(nameof(LoginRequestsPerMinute), "Rate limits and stream limits must be at least 1.");
        if (LiveStreamRecheckSeconds is < 1 or > 300)
            throw new DomainValidationException(nameof(LiveStreamRecheckSeconds), "FreeSpace:LiveStreamRecheckSeconds must be between 1 and 300.");
        if (AccountLockoutFailures is < 10 or > 10_000)
            throw new DomainValidationException(nameof(AccountLockoutFailures), "FreeSpace:AccountLockoutFailures must be between 10 and 10000.");
        if (string.IsNullOrEmpty(Bootstrap.AdminUsername) != string.IsNullOrEmpty(Bootstrap.AdminPassword))
            throw new DomainValidationException(nameof(Bootstrap), "FreeSpace:Bootstrap needs both AdminUsername and AdminPassword, or neither.");

        if (string.IsNullOrWhiteSpace(SessionSigningKey))
        {
            if (!isDevelopment)
                throw new DomainValidationException(nameof(SessionSigningKey), "FreeSpace:SessionSigningKey is required outside Development (generate one with: openssl rand -base64 48).");
            return RandomNumberGenerator.GetBytes(HmacSessionTokenService.MinimumKeyLength * 2);
        }

        byte[] key;
        try { key = Convert.FromBase64String(SessionSigningKey.Trim()); }
        catch (FormatException) { throw new DomainValidationException(nameof(SessionSigningKey), "FreeSpace:SessionSigningKey must be base64."); }
        if (key.Length < HmacSessionTokenService.MinimumKeyLength)
            throw new DomainValidationException(nameof(SessionSigningKey), $"FreeSpace:SessionSigningKey must decode to at least {HmacSessionTokenService.MinimumKeyLength} bytes.");
        return key;
    }
}
