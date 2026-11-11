using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Application.Occupancy;
using FreeSpace.Application.Security;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Users;

/// <summary>Input for creating an account. Instructors need <see cref="EmployeeId"/> and <see cref="Title"/>.</summary>
public sealed record UserData(
    UserType UserType,
    string Username,
    string FullName,
    string? Email,
    string Password,
    string? EmployeeId = null,
    InstructorTitle? Title = null,
    string? Department = null,
    string? Office = null,
    IReadOnlyCollection<string>? PermissionCodes = null);

public sealed record UserProfileData(string FullName, string? Email);

/// <summary>
/// UC-7: create, edit, grant permissions to, and retire accounts. Never leaves the system without a user manager, and never lets
/// MANAGE_USERS become a back door to other permissions (OWASP A01, vertical privilege escalation): a manager can only hand out
/// permissions they hold themselves, and cannot touch an account that holds a permission they lack. The two instructor defaults
/// (VIEW_ROOMS, CHECK_IN) define the account type, so they are exempt from both rules; a full administrator holds everything and is unaffected.
/// </summary>
public sealed class UserManagementService
{
    private static readonly HashSet<string> InstructorBaseline = [.. PermissionCodes.InstructorDefaults];

    private readonly IUserRepository _users;
    private readonly IPermissionRepository _permissions;
    private readonly IDeviceRepository _devices;
    private readonly OccupancyService _occupancy;
    private readonly ITokenRevocationStore _revocations;
    private readonly TimeProvider _clock;
    private readonly int _passwordIterations;

    public UserManagementService(IUserRepository users, IPermissionRepository permissions, IDeviceRepository devices,
        OccupancyService occupancy, ITokenRevocationStore revocations, TimeProvider clock, AuthOptions? options = null)
    {
        _users = users;
        _permissions = permissions;
        _devices = devices;
        _occupancy = occupancy;
        _revocations = revocations;
        _clock = clock;
        _passwordIterations = (options ?? new AuthOptions()).PasswordIterations;
    }

    public async Task<User> CreateUserAsync(Actor actor, UserData data, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        Guard.NotNull(data, nameof(data));
        if (!Enum.IsDefined(data.UserType))
            throw new DomainValidationException(nameof(data.UserType), "UserType is not a known account type.");

        string username = data.Username?.Trim() ?? string.Empty;
        if (username.Length > 0 && await _users.FindByUsernameAsync(username, cancellationToken) is not null)
            throw new ConflictException($"The username {username} is already taken.");

        IReadOnlyCollection<string> codes = data.PermissionCodes
            ?? (data.UserType == UserType.Admin ? PermissionCodes.All : PermissionCodes.InstructorDefaults);
        List<Permission> permissions = await ResolvePermissionsAsync(codes, cancellationToken);
        RequireMayGrant(actor, permissions);
        PasswordHash passwordHash = PasswordHash.Create(data.Password, _passwordIterations);
        Guid id = Guid.CreateVersion7();
        DateTimeOffset now = _clock.GetUtcNow();

        User user = data.UserType switch
        {
            UserType.Instructor => new Instructor(id, data.Username!, data.FullName, data.Email, passwordHash, true, now,
                data.EmployeeId!, data.Title ?? throw new DomainValidationException(nameof(data.Title), "Title is required for an instructor."),
                data.Department, permissions),
            _ => new Admin(id, data.Username!, data.FullName, data.Email, passwordHash, true, now, data.Office, permissions),
        };
        await _users.AddAsync(user, cancellationToken);
        return user;
    }

    public async Task<User> UpdateUserAsync(Actor actor, Guid userId, UserProfileData data, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        Guard.NotNull(data, nameof(data));
        User user = await FindUserAsync(userId, cancellationToken);
        RequireMayManage(actor, user);
        user.UpdateProfile(data.FullName, data.Email);
        await _users.UpdateAsync(user, cancellationToken);
        return user;
    }

    /// <summary>Replaces the account's permission set. Refuses to strip the last active user manager of the right.</summary>
    public async Task<User> SetPermissionsAsync(Actor actor, Guid userId, IReadOnlyCollection<string> permissionCodes, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        Guard.NotNull(permissionCodes, nameof(permissionCodes));
        User user = await FindUserAsync(userId, cancellationToken);
        RequireMayManage(actor, user);
        List<Permission> replacement = await ResolvePermissionsAsync(permissionCodes, cancellationToken);
        RequireMayGrant(actor, replacement);

        bool losesManageUsers = user.HasPermission(PermissionCodes.ManageUsers)
                                && replacement.All(permission => permission.Code != PermissionCodes.ManageUsers);
        if (losesManageUsers) await EnsureAnotherUserManagerExistsAsync(user, cancellationToken);

        user.SetPermissions(replacement);
        await _users.UpdateAsync(user, cancellationToken);
        return user;
    }

    /// <summary>
    /// "Deletes" an account (soft delete, so history stays valid): deactivates it, checks the instructor out of any room,
    /// revokes every device and signs out all sessions.
    /// </summary>
    public async Task DeleteUserAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        if (userId == actor.UserId)
            throw new ConflictException("You cannot delete your own account.");
        User user = await FindUserAsync(userId, cancellationToken);
        RequireMayManage(actor, user);
        if (user.IsActive && user.HasPermission(PermissionCodes.ManageUsers))
            await EnsureAnotherUserManagerExistsAsync(user, cancellationToken);

        user.Deactivate();
        await _users.UpdateAsync(user, cancellationToken); // first: no new check-ins can start

        if (user is Instructor)
        {
            await _occupancy.ForceCheckOutAsync(user.Id, cancellationToken);
            foreach (Device device in await _devices.ListAsync(null, user.Id, cancellationToken))
            {
                if (device.Status == DeviceStatus.Revoked) continue;
                device.Revoke();
                await _devices.UpdateAsync(device, cancellationToken);
            }
        }
        _revocations.RevokeAllIssuedUntil(user.Id, _clock.GetUtcNow());
    }

    public async Task<User> ActivateUserAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        User user = await FindUserAsync(userId, cancellationToken);
        RequireMayManage(actor, user);
        user.Activate();
        await _users.UpdateAsync(user, cancellationToken);
        return user;
    }

    /// <summary>Sets a new password for the account and signs out all of its existing sessions.</summary>
    public async Task ResetPasswordAsync(Actor actor, Guid userId, string newPassword, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        User user = await FindUserAsync(userId, cancellationToken);
        RequireMayManage(actor, user);
        user.ChangePassword(PasswordHash.Create(newPassword, _passwordIterations));
        await _users.UpdateAsync(user, cancellationToken);
        _revocations.RevokeAllIssuedUntil(user.Id, _clock.GetUtcNow());
    }

    public async Task<IReadOnlyList<User>> ListUsersAsync(Actor actor, UserType? type, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        IReadOnlyList<User> all = await _users.ListAsync(type, cancellationToken);
        return all.OrderBy(user => user.Username, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The catalogue of permission codes an administrator can grant.</summary>
    public async Task<IReadOnlyList<Permission>> ListPermissionsAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        IReadOnlyList<Permission> all = await _permissions.ListAsync(cancellationToken);
        return all.OrderBy(permission => permission.Code, StringComparer.Ordinal).ToList();
    }

    public async Task<User> GetUserAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageUsers);
        return await FindUserAsync(userId, cancellationToken);
    }

    /// <summary>Nobody can give away a permission they do not hold (the instructor baseline excepted).</summary>
    private static void RequireMayGrant(Actor actor, IEnumerable<Permission> granted)
    {
        string? forbidden = granted.Select(permission => permission.Code)
            .Where(code => !actor.Has(code) && !InstructorBaseline.Contains(code))
            .Order(StringComparer.Ordinal).FirstOrDefault();
        if (forbidden is not null)
            throw new ForbiddenException($"You cannot grant {forbidden} because you do not hold it yourself.");
    }

    /// <summary>An account that holds a permission the actor lacks is out of the actor's reach (taking it over would be escalation). Your own account is always yours.</summary>
    private static void RequireMayManage(Actor actor, User target)
    {
        if (target.Id == actor.UserId) return;
        string? beyond = target.Permissions.Select(permission => permission.Code)
            .Where(code => !actor.Has(code) && !InstructorBaseline.Contains(code))
            .Order(StringComparer.Ordinal).FirstOrDefault();
        if (beyond is not null)
            throw new ForbiddenException($"You cannot manage this account because it holds {beyond}, which you do not hold yourself.");
    }

    private async Task<User> FindUserAsync(Guid userId, CancellationToken cancellationToken)
        => await _users.FindByIdAsync(userId, cancellationToken) ?? throw new NotFoundException("User not found.");

    private async Task EnsureAnotherUserManagerExistsAsync(User user, CancellationToken cancellationToken)
    {
        if (user.IsActive && await _users.CountActiveWithPermissionAsync(PermissionCodes.ManageUsers, user.Id, cancellationToken) == 0)
            throw new ConflictException("This is the last active account that can manage users.");
    }

    private async Task<List<Permission>> ResolvePermissionsAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        Dictionary<string, Permission> catalog = (await _permissions.ListAsync(cancellationToken)).ToDictionary(permission => permission.Code, StringComparer.Ordinal);
        List<Permission> resolved = [];
        foreach (string rawCode in codes)
        {
            string code = rawCode?.Trim() ?? string.Empty;
            if (!catalog.TryGetValue(code, out Permission? permission))
                throw new DomainValidationException("permissionCodes", $"Unknown permission '{code}'.");
            if (!resolved.Contains(permission)) resolved.Add(permission);
        }
        return resolved;
    }
}
