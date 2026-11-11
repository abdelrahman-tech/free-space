using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Application.Users;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Users;

// OWASP A01 (Broken Access Control), vertical privilege escalation: MANAGE_USERS must not be a back door to every other permission.
// A "delegate" below is an account that holds MANAGE_USERS and nothing else. Rules under test:
//   1. nobody can hand out a permission they do not hold (the instructor baseline VIEW_ROOMS + CHECK_IN is exempt: it defines the account type);
//   2. nobody can change, reset, deactivate or reactivate an account that holds a permission they lack (account takeover of a superior).

internal sealed class DelegateWorld
{
    public TestWorld World { get; } = new();
    public Admin Delegate { get; }
    public Actor DelegateActor { get; }

    public DelegateWorld(params string[] delegatePermissions)
    {
        Delegate = World.AddAdmin("delegate", delegatePermissions.Length == 0 ? [PermissionCodes.ManageUsers] : delegatePermissions);
        DelegateActor = TestWorld.ActorFor(Delegate);
    }

    public async Task<User> StoredAsync(Guid id) => (await World.Users.FindByIdAsync(id, CancellationToken.None))!;

    public async Task<string[]> CodesOfAsync(Guid id) => (await StoredAsync(id)).Permissions.Select(permission => permission.Code).Order(StringComparer.Ordinal).ToArray();
}

public sealed class UserManagementGrantLimitTests
{
    private readonly DelegateWorld _w = new();

    [Fact]
    public async Task SetPermissionsAsync_GrantingAPermissionTheActorLacks_IsForbiddenAndChangesNothing()
    {
        Instructor target = _w.World.AddInstructor();
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.SetPermissionsAsync(_w.DelegateActor, target.Id, [PermissionCodes.ViewRooms, PermissionCodes.ManageRooms], CancellationToken.None));
        Assert.Equal(new[] { PermissionCodes.CheckIn, PermissionCodes.ViewRooms }, await _w.CodesOfAsync(target.Id));
    }

    [Fact]
    public async Task SetPermissionsAsync_ADelegateGrantingItselfEverything_IsForbidden()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.SetPermissionsAsync(_w.DelegateActor, _w.Delegate.Id, PermissionCodes.All, CancellationToken.None));
        Assert.Equal(new[] { PermissionCodes.ManageUsers }, await _w.CodesOfAsync(_w.Delegate.Id));
    }

    [Fact]
    public async Task SetPermissionsAsync_GrantingAPermissionTheActorHolds_Succeeds()
    {
        Instructor target = _w.World.AddInstructor();
        User updated = await _w.World.UserService.SetPermissionsAsync(_w.DelegateActor, target.Id, [PermissionCodes.ViewRooms, PermissionCodes.CheckIn, PermissionCodes.ManageUsers], CancellationToken.None);
        Assert.True(updated.HasPermission(PermissionCodes.ManageUsers));
    }

    [Fact]
    public async Task SetPermissionsAsync_TheInstructorBaselineCanAlwaysBeGranted()
    {
        Instructor target = _w.World.AddInstructor("dr.empty", true);
        await _w.World.UserService.SetPermissionsAsync(TestWorld.ActorFor(_w.World.AddAdmin("manager.only", PermissionCodes.ManageUsers)), target.Id, [], CancellationToken.None);
        User updated = await _w.World.UserService.SetPermissionsAsync(_w.DelegateActor, target.Id, [PermissionCodes.CheckIn, PermissionCodes.ViewRooms], CancellationToken.None);
        Assert.Equal(new[] { PermissionCodes.CheckIn, PermissionCodes.ViewRooms }, updated.Permissions.Select(permission => permission.Code).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task SetPermissionsAsync_AFullAdministratorCanGrantAnything()
    {
        Instructor target = _w.World.AddInstructor();
        User updated = await _w.World.UserService.SetPermissionsAsync(_w.World.AdminActor, target.Id, PermissionCodes.All, CancellationToken.None);
        Assert.Equal(PermissionCodes.All.Count, updated.Permissions.Count);
    }

    [Fact]
    public async Task SetPermissionsAsync_AMixedListWithOneForbiddenCode_IsRejectedAsAWhole()
    {
        DelegateWorld partial = new(PermissionCodes.ManageUsers, PermissionCodes.ManageRooms);
        Instructor target = partial.World.AddInstructor();
        await Assert.ThrowsAsync<ForbiddenException>(() => partial.World.UserService.SetPermissionsAsync(partial.DelegateActor, target.Id,
            [PermissionCodes.ViewRooms, PermissionCodes.ManageRooms, PermissionCodes.ViewReports], CancellationToken.None));
        Assert.Equal(new[] { PermissionCodes.CheckIn, PermissionCodes.ViewRooms }, await partial.CodesOfAsync(target.Id));
    }
}

public sealed class UserManagementCreateGrantLimitTests
{
    private readonly DelegateWorld _w = new();

    [Fact]
    public async Task CreateUserAsync_AdminWithDefaultPermissionsByADelegate_IsForbiddenAndNothingIsCreated()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.CreateUserAsync(_w.DelegateActor, UserFixtures.NewAdmin("evil.admin"), CancellationToken.None));
        Assert.Null(await _w.World.Users.FindByUsernameAsync("evil.admin", CancellationToken.None));
    }

    [Fact]
    public async Task CreateUserAsync_InstructorWithDefaultPermissionsByADelegate_Succeeds()
    {
        User created = await _w.World.UserService.CreateUserAsync(_w.DelegateActor, UserFixtures.NewInstructor("dr.fresh"), CancellationToken.None);
        Assert.Equal(new[] { PermissionCodes.CheckIn, PermissionCodes.ViewRooms }, created.Permissions.Select(permission => permission.Code).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task CreateUserAsync_InstructorWithAnExplicitPermissionTheDelegateLacks_IsForbidden()
        => await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.CreateUserAsync(_w.DelegateActor,
            UserFixtures.NewInstructor("dr.powerful", codes: [PermissionCodes.ViewRooms, PermissionCodes.ManageDevices]), CancellationToken.None));

    [Fact]
    public async Task CreateUserAsync_AdminWithPermissionsWithinTheDelegatesOwn_Succeeds()
    {
        User created = await _w.World.UserService.CreateUserAsync(_w.DelegateActor, UserFixtures.NewAdmin("junior.admin", [PermissionCodes.ManageUsers]), CancellationToken.None);
        Assert.Equal(new[] { PermissionCodes.ManageUsers }, created.Permissions.Select(permission => permission.Code).ToArray());
    }

    [Fact]
    public async Task CreateUserAsync_AdminWithDefaultPermissionsByAFullAdministrator_GetsEverything()
    {
        User created = await _w.World.UserService.CreateUserAsync(_w.World.AdminActor, UserFixtures.NewAdmin("second.admin"), CancellationToken.None);
        Assert.Equal(PermissionCodes.All.Count, created.Permissions.Count);
    }
}

public sealed class UserManagementSuperiorResetTests
{
    private readonly DelegateWorld _w = new();

    [Fact]
    public async Task ResetPasswordAsync_ADelegateOnTheAdministrator_IsForbiddenAndThePasswordStillWorks()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.ResetPasswordAsync(_w.DelegateActor, _w.World.Admin.Id, "Takeover-Pass-1", CancellationToken.None));
        Assert.True((await _w.StoredAsync(_w.World.Admin.Id)).VerifyPassword(TestWorld.AdminPassword));
    }

    [Fact]
    public async Task ResetPasswordAsync_ADelegateOnAnInstructor_Succeeds()
    {
        Instructor target = _w.World.AddInstructor();
        await _w.World.UserService.ResetPasswordAsync(_w.DelegateActor, target.Id, "Reset-Pass-456", CancellationToken.None);
        Assert.True((await _w.StoredAsync(target.Id)).VerifyPassword("Reset-Pass-456"));
    }

    [Fact]
    public async Task ResetPasswordAsync_ADelegateOnAPeerWithTheSamePermissions_Succeeds()
    {
        Admin peer = _w.World.AddAdmin("peer.delegate", PermissionCodes.ManageUsers);
        await _w.World.UserService.ResetPasswordAsync(_w.DelegateActor, peer.Id, "Reset-Pass-456", CancellationToken.None);
        Assert.True((await _w.StoredAsync(peer.Id)).VerifyPassword("Reset-Pass-456"));
    }

    [Fact]
    public async Task ResetPasswordAsync_AFullAdministratorOnADelegate_Succeeds()
    {
        await _w.World.UserService.ResetPasswordAsync(_w.World.AdminActor, _w.Delegate.Id, "Reset-Pass-456", CancellationToken.None);
        Assert.True((await _w.StoredAsync(_w.Delegate.Id)).VerifyPassword("Reset-Pass-456"));
    }

    [Fact]
    public async Task ResetPasswordAsync_ADelegateOnItself_Succeeds()
    {
        await _w.World.UserService.ResetPasswordAsync(_w.DelegateActor, _w.Delegate.Id, "Reset-Pass-456", CancellationToken.None);
        Assert.True((await _w.StoredAsync(_w.Delegate.Id)).VerifyPassword("Reset-Pass-456"));
    }
}

public sealed class UserManagementSuperiorDeleteTests
{
    private readonly DelegateWorld _w = new();

    [Fact]
    public async Task DeleteUserAsync_ADelegateOnTheAdministrator_IsForbiddenAndTheAdministratorStaysActive()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.DeleteUserAsync(_w.DelegateActor, _w.World.Admin.Id, CancellationToken.None));
        Assert.True((await _w.StoredAsync(_w.World.Admin.Id)).IsActive);
    }

    [Fact]
    public async Task DeleteUserAsync_ADelegateOnAnInstructor_Succeeds()
    {
        Instructor target = _w.World.AddInstructor();
        await _w.World.UserService.DeleteUserAsync(_w.DelegateActor, target.Id, CancellationToken.None);
        Assert.False((await _w.StoredAsync(target.Id)).IsActive);
    }

    [Fact]
    public async Task DeleteUserAsync_ADelegateOnAPeer_Succeeds()
    {
        Admin peer = _w.World.AddAdmin("peer.delegate", PermissionCodes.ManageUsers);
        await _w.World.UserService.DeleteUserAsync(_w.DelegateActor, peer.Id, CancellationToken.None);
        Assert.False((await _w.StoredAsync(peer.Id)).IsActive);
    }

    [Fact]
    public async Task DeleteUserAsync_AFullAdministratorOnADelegate_Succeeds()
    {
        await _w.World.UserService.DeleteUserAsync(_w.World.AdminActor, _w.Delegate.Id, CancellationToken.None);
        Assert.False((await _w.StoredAsync(_w.Delegate.Id)).IsActive);
    }

    [Fact]
    public async Task DeleteUserAsync_ADelegateOnAnInstructorWhoHoldsAnExtraPermission_IsForbidden()
    {
        Instructor extra = _w.World.AddInstructor("dr.extra", true, PermissionCodes.ViewRooms, PermissionCodes.CheckIn, PermissionCodes.ViewReports);
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.DeleteUserAsync(_w.DelegateActor, extra.Id, CancellationToken.None));
        Assert.True((await _w.StoredAsync(extra.Id)).IsActive);
    }
}

public sealed class UserManagementSuperiorUpdateTests
{
    private readonly DelegateWorld _w = new();

    [Fact]
    public async Task UpdateUserAsync_ADelegateOnTheAdministrator_IsForbiddenAndTheProfileIsUnchanged()
    {
        string before = (await _w.StoredAsync(_w.World.Admin.Id)).Email!;
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.UpdateUserAsync(_w.DelegateActor, _w.World.Admin.Id, new UserProfileData("Renamed", "attacker@evil.example"), CancellationToken.None));
        Assert.Equal(before, (await _w.StoredAsync(_w.World.Admin.Id)).Email);
    }

    [Fact]
    public async Task UpdateUserAsync_ADelegateOnAnInstructor_Succeeds()
    {
        Instructor target = _w.World.AddInstructor();
        User updated = await _w.World.UserService.UpdateUserAsync(_w.DelegateActor, target.Id, new UserProfileData("Dr Renamed", "renamed@college.edu"), CancellationToken.None);
        Assert.Equal("Dr Renamed", updated.FullName);
    }

    [Fact]
    public async Task UpdateUserAsync_ADelegateOnItself_Succeeds()
    {
        User updated = await _w.World.UserService.UpdateUserAsync(_w.DelegateActor, _w.Delegate.Id, new UserProfileData("Delegate Renamed", null), CancellationToken.None);
        Assert.Equal("Delegate Renamed", updated.FullName);
    }

    [Fact]
    public async Task UpdateUserAsync_AFullAdministratorOnADelegate_Succeeds()
    {
        User updated = await _w.World.UserService.UpdateUserAsync(_w.World.AdminActor, _w.Delegate.Id, new UserProfileData("By Admin", null), CancellationToken.None);
        Assert.Equal("By Admin", updated.FullName);
    }

    [Fact]
    public async Task UpdateUserAsync_ADelegateOnAPeer_Succeeds()
    {
        Admin peer = _w.World.AddAdmin("peer.delegate", PermissionCodes.ManageUsers);
        User updated = await _w.World.UserService.UpdateUserAsync(_w.DelegateActor, peer.Id, new UserProfileData("Peer Renamed", null), CancellationToken.None);
        Assert.Equal("Peer Renamed", updated.FullName);
    }
}

public sealed class UserManagementSuperiorActivateTests
{
    private readonly DelegateWorld _w = new();

    private async Task<Admin> DeactivatedAdminAsync()
    {
        Admin admin = _w.World.AddAdmin("sleeping.admin");
        await _w.World.UserService.DeleteUserAsync(_w.World.AdminActor, admin.Id, CancellationToken.None);
        return admin;
    }

    [Fact]
    public async Task ActivateUserAsync_ADelegateOnADeactivatedAdministrator_IsForbidden()
    {
        Admin sleeping = await DeactivatedAdminAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.ActivateUserAsync(_w.DelegateActor, sleeping.Id, CancellationToken.None));
        Assert.False((await _w.StoredAsync(sleeping.Id)).IsActive);
    }

    [Fact]
    public async Task ActivateUserAsync_AFullAdministratorOnADeactivatedAdministrator_Succeeds()
    {
        Admin sleeping = await DeactivatedAdminAsync();
        Assert.True((await _w.World.UserService.ActivateUserAsync(_w.World.AdminActor, sleeping.Id, CancellationToken.None)).IsActive);
    }

    [Fact]
    public async Task ActivateUserAsync_ADelegateOnADeactivatedInstructor_Succeeds()
    {
        Instructor gone = _w.World.AddInstructor("dr.gone", isActive: false);
        Assert.True((await _w.World.UserService.ActivateUserAsync(_w.DelegateActor, gone.Id, CancellationToken.None)).IsActive);
    }

    [Fact]
    public async Task ActivateUserAsync_ADelegateOnAnActiveInstructor_IsAHarmlessNoOp()
    {
        Instructor active = _w.World.AddInstructor();
        Assert.True((await _w.World.UserService.ActivateUserAsync(_w.DelegateActor, active.Id, CancellationToken.None)).IsActive);
    }

    [Fact]
    public async Task ActivateUserAsync_ADelegateOnAUnknownUser_ThrowsNotFound()
        => await Assert.ThrowsAsync<NotFoundException>(() => _w.World.UserService.ActivateUserAsync(_w.DelegateActor, Guid.CreateVersion7(), CancellationToken.None));
}

public sealed class UserManagementSuperiorPermissionsTests
{
    private readonly DelegateWorld _w = new();

    [Fact]
    public async Task SetPermissionsAsync_ADelegateStrippingTheAdministrator_IsForbiddenAndNothingChanges()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.SetPermissionsAsync(_w.DelegateActor, _w.World.Admin.Id, [PermissionCodes.ManageUsers], CancellationToken.None));
        Assert.Equal(PermissionCodes.All.Count, (await _w.StoredAsync(_w.World.Admin.Id)).Permissions.Count);
    }

    [Fact]
    public async Task SetPermissionsAsync_ADelegateRevokingItsOwnPermission_StillWorksWhenAnotherManagerExists()
    {
        await _w.World.UserService.SetPermissionsAsync(_w.DelegateActor, _w.Delegate.Id, [], CancellationToken.None);
        Assert.Empty((await _w.StoredAsync(_w.Delegate.Id)).Permissions);
    }

    [Fact]
    public async Task SetPermissionsAsync_ADelegateOnAnInstructorWithExtraPermissions_IsForbidden()
    {
        Instructor extra = _w.World.AddInstructor("dr.extra", true, PermissionCodes.ViewRooms, PermissionCodes.CheckIn, PermissionCodes.ManageRooms);
        await Assert.ThrowsAsync<ForbiddenException>(() => _w.World.UserService.SetPermissionsAsync(_w.DelegateActor, extra.Id, [], CancellationToken.None));
        Assert.Contains(PermissionCodes.ManageRooms, await _w.CodesOfAsync(extra.Id));
    }

    [Fact]
    public async Task SetPermissionsAsync_AFullAdministratorOnADelegate_Succeeds()
    {
        User updated = await _w.World.UserService.SetPermissionsAsync(_w.World.AdminActor, _w.Delegate.Id, PermissionCodes.All, CancellationToken.None);
        Assert.Equal(PermissionCodes.All.Count, updated.Permissions.Count);
    }

    [Fact]
    public async Task SetPermissionsAsync_ADelegateOnAnInstructorWithOnlyBaseline_RemovingThemSucceeds()
    {
        Instructor target = _w.World.AddInstructor();
        User updated = await _w.World.UserService.SetPermissionsAsync(_w.DelegateActor, target.Id, [PermissionCodes.ViewRooms], CancellationToken.None);
        Assert.Equal(new[] { PermissionCodes.ViewRooms }, updated.Permissions.Select(permission => permission.Code).ToArray());
    }
}
