using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Common;

/// <summary>The authenticated caller of an application service: who they are and what they may do.</summary>
public sealed record Actor(Guid UserId, UserType UserType, IReadOnlySet<string> Permissions)
{
    /// <summary>Snapshots the identity and permission codes of <paramref name="user"/>.</summary>
    public static Actor From(User user)
    {
        Guard.NotNull(user, nameof(user));
        return new Actor(user.Id, user.UserType, user.Permissions.Select(permission => permission.Code).ToHashSet(StringComparer.Ordinal));
    }

    public bool Has(string permissionCode) => Permissions.Contains(permissionCode);

    /// <summary>Throws <see cref="ForbiddenException"/> unless the actor holds <paramref name="permissionCode"/>.</summary>
    public void Require(string permissionCode)
    {
        if (!Has(permissionCode))
            throw new ForbiddenException($"Missing permission {permissionCode}.");
    }

    public void RequireUserType(UserType expected)
    {
        if (UserType != expected)
            throw new ForbiddenException($"Only {expected} accounts can do this.");
    }
}
