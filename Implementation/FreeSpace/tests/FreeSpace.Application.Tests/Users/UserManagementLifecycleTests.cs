using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Users;

public sealed class UserManagementDeleteTests
{
    private readonly TestWorld _world = new();

    private async Task<User> StoredAsync(Guid id) => (await _world.Users.FindByIdAsync(id, CancellationToken.None))!;

    [Fact]
    public async Task DeleteUserAsync_CheckedInInstructor_IsDeactivatedCheckedOutAndTheirDevicesRevoked()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(phone, hall);

        await _world.UserService.DeleteUserAsync(_world.AdminActor, phone.Owner.Id, CancellationToken.None);

        Assert.False((await StoredAsync(phone.Owner.Id)).IsActive);
        Assert.Equal(CheckOutType.Manual, Assert.Single(_world.Occupancy.All).CheckOutType);
        Assert.Equal(RoomStatus.Available, (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.Status);
        Assert.Equal(DeviceStatus.Revoked, (await _world.Devices.FindByIdAsync(phone.Device.Id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task DeleteUserAsync_ExistingSessions_AreSignedOutAndLoginIsRefused()
    {
        Instructor instructor = _world.AddInstructor();
        LoginResult login = await _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None);
        await _world.UserService.DeleteUserAsync(_world.AdminActor, instructor.Id, CancellationToken.None);
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(login.Token, CancellationToken.None));
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None));
    }

    [Fact]
    public async Task DeleteUserAsync_AlreadyInactiveUser_IsIdempotent()
    {
        Instructor gone = _world.AddInstructor("dr.gone", isActive: false);
        await _world.UserService.DeleteUserAsync(_world.AdminActor, gone.Id, CancellationToken.None);
        Assert.False((await StoredAsync(gone.Id)).IsActive);
    }

    [Fact]
    public async Task DeleteUserAsync_OnlyTheTargetsDevicesAndSessionsAreAffected()
    {
        Phone target = _world.AddPhone("dr.target");
        Phone bystander = _world.AddPhone("dr.bystander");
        await _world.CheckInAsync(bystander, _world.AddHall());
        await _world.UserService.DeleteUserAsync(_world.AdminActor, target.Owner.Id, CancellationToken.None);
        Assert.Equal(DeviceStatus.Approved, (await _world.Devices.FindByIdAsync(bystander.Device.Id, CancellationToken.None))!.Status);
        Assert.NotNull(await _world.Occupancy.FindActiveByInstructorAsync(bystander.Owner.Id, CancellationToken.None));
    }

    [Fact]
    public async Task DeleteUserAsync_InstructorWithSeveralDevicesOfMixedStates_RevokesAllOfThem()
    {
        Instructor owner = _world.AddInstructor();
        Phone approved = _world.AddDeviceFor(owner);
        Phone pending = _world.AddDeviceFor(owner, approved: false);
        Phone already = _world.AddDeviceFor(owner, revoked: true);
        await _world.UserService.DeleteUserAsync(_world.AdminActor, owner.Id, CancellationToken.None);
        foreach (Phone phone in new[] { approved, pending, already })
            Assert.Equal(DeviceStatus.Revoked, (await _world.Devices.FindByIdAsync(phone.Device.Id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task DeleteUserAsync_InstructorNotCheckedIn_StillSucceeds()
    {
        Instructor idle = _world.AddInstructor("dr.idle");
        await _world.UserService.DeleteUserAsync(_world.AdminActor, idle.Id, CancellationToken.None);
        Assert.Empty(_world.Occupancy.All);
    }
}

public sealed class UserManagementDeleteGuardTests
{
    private readonly TestWorld _world = new();

    private async Task<User> StoredAsync(Guid id) => (await _world.Users.FindByIdAsync(id, CancellationToken.None))!;

    [Fact] public async Task DeleteUserAsync_OwnAccount_Conflicts() { await Assert.ThrowsAsync<ConflictException>(() => _world.UserService.DeleteUserAsync(_world.AdminActor, _world.Admin.Id, CancellationToken.None)); Assert.True((await StoredAsync(_world.Admin.Id)).IsActive); }
    [Fact] public async Task DeleteUserAsync_UnknownUser_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.UserService.DeleteUserAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task DeleteUserAsync_WithoutManageUsers_IsForbidden() { Instructor target = _world.AddInstructor("dr.target"); await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.DeleteUserAsync(TestWorld.ActorFor(_world.AddInstructor("dr.caller")), target.Id, CancellationToken.None)); Assert.True((await StoredAsync(target.Id)).IsActive); }

    [Fact]
    public async Task DeleteUserAsync_AnotherAdministratorWhenAManagerRemains_IsAllowed()
    {
        Admin second = _world.AddAdmin("admin.second");
        await _world.UserService.DeleteUserAsync(_world.AdminActor, second.Id, CancellationToken.None);
        Assert.False((await StoredAsync(second.Id)).IsActive);
    }

    [Fact]
    public async Task DeleteUserAsync_TheLastActiveManagerAsSeenByTheStore_Conflicts_EvenIfTheCallersSnapshotStillClaimsTheRight()
    {
        Admin caller = _world.AddAdmin("admin.second");
        Actor staleSnapshot = TestWorld.ActorFor(caller);
        User storedCaller = await StoredAsync(caller.Id);
        storedCaller.SetPermissions([]);
        await _world.Users.UpdateAsync(storedCaller, CancellationToken.None); // rights removed after the caller's token was resolved
        await Assert.ThrowsAsync<ConflictException>(() => _world.UserService.DeleteUserAsync(staleSnapshot, _world.Admin.Id, CancellationToken.None));
        Assert.True((await StoredAsync(_world.Admin.Id)).IsActive);
    }

}

public sealed class UserManagementActivateTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task ActivateUserAsync_DeletedAccount_CanLogInAgain()
    {
        Instructor instructor = _world.AddInstructor();
        await _world.UserService.DeleteUserAsync(_world.AdminActor, instructor.Id, CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await _world.UserService.ActivateUserAsync(_world.AdminActor, instructor.Id, CancellationToken.None);
        Assert.NotNull(await _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None));
    }

    [Fact]
    public async Task ActivateUserAsync_DevicesRevokedByTheDeletion_StayRevoked()
    {
        Phone phone = _world.AddPhone();
        await _world.UserService.DeleteUserAsync(_world.AdminActor, phone.Owner.Id, CancellationToken.None);
        await _world.UserService.ActivateUserAsync(_world.AdminActor, phone.Owner.Id, CancellationToken.None);
        Assert.Equal(DeviceStatus.Revoked, (await _world.Devices.FindByIdAsync(phone.Device.Id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task ActivateUserAsync_TokensIssuedBeforeTheDeletion_StayDead()
    {
        Instructor instructor = _world.AddInstructor();
        LoginResult before = await _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None);
        await _world.UserService.DeleteUserAsync(_world.AdminActor, instructor.Id, CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await _world.UserService.ActivateUserAsync(_world.AdminActor, instructor.Id, CancellationToken.None);
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(before.Token, CancellationToken.None));
    }

    [Fact] public async Task ActivateUserAsync_AlreadyActive_IsANoOp() { Instructor instructor = _world.AddInstructor(); Assert.True((await _world.UserService.ActivateUserAsync(_world.AdminActor, instructor.Id, CancellationToken.None)).IsActive); }
    [Fact] public async Task ActivateUserAsync_UnknownUser_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.UserService.ActivateUserAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task ActivateUserAsync_WithoutManageUsers_IsForbidden() { Instructor gone = _world.AddInstructor("dr.gone", isActive: false); await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.ActivateUserAsync(TestWorld.ActorFor(_world.AddInstructor()), gone.Id, CancellationToken.None)); }
}

public sealed class UserManagementResetPasswordTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task ResetPasswordAsync_NewPasswordWorksAndTheOldOneDoesNot()
    {
        Instructor instructor = _world.AddInstructor();
        await _world.UserService.ResetPasswordAsync(_world.AdminActor, instructor.Id, "Reset-Pass-456", CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.NotNull(await _world.Auth.LoginAsync(instructor.Username, "Reset-Pass-456", CancellationToken.None));
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None));
    }

    [Fact]
    public async Task ResetPasswordAsync_SignsOutTheAccountsExistingSessions()
    {
        Instructor instructor = _world.AddInstructor();
        LoginResult login = await _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None);
        await _world.UserService.ResetPasswordAsync(_world.AdminActor, instructor.Id, "Reset-Pass-456", CancellationToken.None);
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(login.Token, CancellationToken.None));
    }

    [Fact]
    public async Task ResetPasswordAsync_DoesNotSignOutOtherAccounts()
    {
        Instructor target = _world.AddInstructor("dr.target");
        Instructor other = _world.AddInstructor("dr.other");
        LoginResult otherLogin = await _world.Auth.LoginAsync(other.Username, TestWorld.InstructorPassword, CancellationToken.None);
        await _world.UserService.ResetPasswordAsync(_world.AdminActor, target.Id, "Reset-Pass-456", CancellationToken.None);
        Assert.NotNull(await _world.Auth.AuthenticateAsync(otherLogin.Token, CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234567")]
    [InlineData(null)]
    public async Task ResetPasswordAsync_UnacceptablePassword_IsRejectedAndTheOldOneStillWorks(string? password)
    {
        Instructor instructor = _world.AddInstructor();
        Assert.Equal("plainPassword", await TestData.ValidationParameterAsync(() => _world.UserService.ResetPasswordAsync(_world.AdminActor, instructor.Id, password!, CancellationToken.None)));
        Assert.True((await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!.VerifyPassword(TestWorld.InstructorPassword));
    }

    [Fact] public async Task ResetPasswordAsync_UnknownUser_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.UserService.ResetPasswordAsync(_world.AdminActor, Guid.CreateVersion7(), "Reset-Pass-456", CancellationToken.None));
    [Fact] public async Task ResetPasswordAsync_WithoutManageUsers_IsForbidden() { Instructor instructor = _world.AddInstructor(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.ResetPasswordAsync(TestWorld.ActorFor(instructor), instructor.Id, "Reset-Pass-456", CancellationToken.None)); }
}
