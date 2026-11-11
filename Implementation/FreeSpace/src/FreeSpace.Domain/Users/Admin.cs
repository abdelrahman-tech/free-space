using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Users;

/// <summary>System administrator (Student Affairs or college administration).</summary>
public sealed class Admin : User
{
    public const int MaximumOfficeLength = 100;

    public Admin(
        Guid id,
        string username,
        string fullName,
        string? email,
        PasswordHash passwordHash,
        bool isActive,
        DateTimeOffset createdAt,
        string? office,
        IEnumerable<Permission>? permissions = null)
        : base(id, username, fullName, email, passwordHash, isActive, createdAt, permissions)
    {
        Office = Guard.OptionalText(office, nameof(office), MaximumOfficeLength);
    }

    /// <summary>Administrative unit, for example "Student Affairs".</summary>
    public string? Office { get; }

    public override UserType UserType => UserType.Admin;
}
