using System.Globalization;
using System.Text;

namespace FreeSpace.Web.Security;

/// <summary>
/// The security audit trail (OWASP A09): who signed in or failed to, who was refused, and who changed what. Written to the
/// <c>FreeSpace.Audit</c> logger category so operators can route it separately. Never receives passwords, tokens or cookies, and
/// everything an attacker can choose (usernames) is neutralised first so it cannot forge or hide log lines.
/// </summary>
public sealed class AuditLog(ILoggerFactory loggerFactory)
{
    public const string CategoryName = "FreeSpace.Audit";

    private const int MaximumLoggedTextLength = 64;

    private readonly ILogger _logger = loggerFactory.CreateLogger(CategoryName);

    public void LoginSucceeded(Guid userId, string? clientAddress)
        => _logger.LogInformation("Sign-in succeeded for user {UserId} from {ClientAddress}", userId, Address(clientAddress));

    public void LoginFailed(string? username, string? clientAddress)
        => _logger.LogWarning("Sign-in failed for username '{Username}' from {ClientAddress}", Sanitize(username), Address(clientAddress));

    public void LoginRefused(string? username, string? clientAddress)
        => _logger.LogWarning("Sign-in refused because the account is temporarily locked: username '{Username}' from {ClientAddress}", Sanitize(username), Address(clientAddress));

    /// <summary>A request the server turned away (401, 403, 429). <paramref name="route"/> is the route template, never the raw path.</summary>
    public void RequestRefused(string method, string route, int status, Guid? userId, string? clientAddress)
    {
        string who = userId is { } id ? $"user {id}" : "no signed-in user";
        LogLevel level = status == StatusCodes.Status401Unauthorized ? LogLevel.Information : LogLevel.Warning;
        _logger.Log(level, "Request refused: {Method} {Route} returned {Status} for {Who} from {ClientAddress}", Sanitize(method), route, status, who, Address(clientAddress));
    }

    /// <summary>A state-changing request that succeeded: the administrative trail.</summary>
    public void Changed(string method, string route, int status, Guid userId, Guid? targetId, string? clientAddress)
        => _logger.LogInformation("Change: {Method} {Route} returned {Status} by user {UserId} on {TargetId} from {ClientAddress}",
            Sanitize(method), route, status, userId, targetId?.ToString() ?? "-", Address(clientAddress));

    /// <summary>Replaces control, line-separator and invisible formatting characters with '?' and caps the length, so a value cannot start a new log line.</summary>
    public static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        bool truncated = value.Length > MaximumLoggedTextLength;
        string head = truncated ? value[..MaximumLoggedTextLength] : value;
        StringBuilder builder = new(head.Length + 1);
        foreach (char character in head)
        {
            UnicodeCategory category = char.GetUnicodeCategory(character);
            bool unsafeCharacter = category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            builder.Append(unsafeCharacter ? '?' : character);
        }
        if (truncated) builder.Append('…');
        return builder.ToString();
    }

    private static string Address(string? clientAddress) => string.IsNullOrEmpty(clientAddress) ? "unknown address" : Sanitize(clientAddress);
}
