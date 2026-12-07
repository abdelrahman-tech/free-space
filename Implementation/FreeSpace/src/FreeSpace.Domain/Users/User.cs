using System.Text.RegularExpressions;
using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Users;

/// <summary>Abstract account. Specialised by <see cref="Instructor"/> and <see cref="Admin"/>.</summary>
public abstract partial class User
{
    public const int MaximumUsernameLength = 64;
    public const int MaximumFullNameLength = 150;
    public const int MaximumEmailLength = 254;

    private readonly HashSet<Permission> _permissions;

    protected User(
        Guid id,
        string username,
        string fullName,
        string? email,
        PasswordHash passwordHash,
        bool isActive,
        DateTimeOffset createdAt,
        IEnumerable<Permission>? permissions)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        Username = Guard.Matches(Guard.RequiredText(username, nameof(username), MaximumUsernameLength), UsernamePattern(), nameof(username),
            "must be 3-64 characters: letters, digits, '.', '_' or '-'");
        FullName = Guard.RequiredText(fullName, nameof(fullName), MaximumFullNameLength);
        Email = NormalizeEmail(email);
        PasswordHash = Guard.NotNull(passwordHash, nameof(passwordHash));
        IsActive = isActive;
        CreatedAt = createdAt;
        _permissions = permissions is null ? [] : [.. permissions];
    }

    public Guid Id { get; }

    public string Username { get; }

    public string FullName { get; private set; }

    public string? Email { get; private set; }

    public PasswordHash PasswordHash { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    /// <summary>Discriminator persisted in <c>users.user_type</c>.</summary>
    public abstract UserType UserType { get; }

    /// <summary>A snapshot of the granted permissions; it does not change when permissions are replaced later.</summary>
    public IReadOnlyCollection<Permission> Permissions => _permissions.ToArray();

    /// <summary>Constant-time password check; inactive accounts still verify (callers decide about <see cref="IsActive"/>).</summary>
    public bool VerifyPassword(string? plainPassword) => PasswordHash.Verify(plainPassword);

    /// <summary>Case-sensitive permission lookup by code.</summary>
    public bool HasPermission(string? permissionCode)
        => permissionCode is not null && _permissions.Any(permission => string.Equals(permission.Code, permissionCode, StringComparison.Ordinal));

    /// <summary>Soft-deletes the account so historical sessions keep valid references.</summary>
    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;

    /// <summary>Replaces the whole permission set (duplicates collapse; null entries are rejected).</summary>
    public void SetPermissions(IEnumerable<Permission> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        HashSet<Permission> replacement = [];
        foreach (Permission permission in permissions)
            replacement.Add(Guard.NotNull(permission, nameof(permissions)));
        _permissions.Clear();
        _permissions.UnionWith(replacement);
    }

    public void UpdateProfile(string fullName, string? email)
    {
        string validatedName = Guard.RequiredText(fullName, nameof(fullName), MaximumFullNameLength);
        string? validatedEmail = NormalizeEmail(email);
        FullName = validatedName;
        Email = validatedEmail;
    }

    public void ChangePassword(PasswordHash newPasswordHash)
        => PasswordHash = Guard.NotNull(newPasswordHash, nameof(newPasswordHash));

    private static string? NormalizeEmail(string? email)
    {
        string? trimmed = Guard.OptionalText(email, nameof(email), MaximumEmailLength);
        return trimmed is null ? null : Guard.Matches(trimmed, EmailPattern(), nameof(email), "must be a valid e-mail address");
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{3,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex UsernamePattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();
}
