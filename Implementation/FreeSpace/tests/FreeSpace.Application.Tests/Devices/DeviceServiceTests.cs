using FreeSpace.Application.Common;
using FreeSpace.Application.Devices;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Devices;

public sealed class DeviceServiceTests
{
    private readonly TestWorld _world = new();

    private async Task<Device> StoredAsync(Guid deviceId) => (await _world.Devices.FindByIdAsync(deviceId, CancellationToken.None))!;

    // ---- Constructor ----
    [Fact] public void Constructor_DefaultOptions_AllowFiveDevicesAndSixtySecondChallenges() { DeviceOptions options = new(); Assert.Equal(5, options.MaximumLiveDevicesPerInstructor); Assert.Equal(TimeSpan.FromSeconds(60), options.EffectiveChallengeLifetime); }
    [Fact] public void Constructor_ZeroDeviceLimit_Throws() => Assert.Equal("options", TestData.ValidationParameter(() => new TestWorld(deviceOptions: new DeviceOptions(0))));
    [Fact] public void Constructor_NegativeDeviceLimit_Throws() => Assert.Equal("options", TestData.ValidationParameter(() => new TestWorld(deviceOptions: new DeviceOptions(-3))));
    [Fact] public void Constructor_LimitOfOne_IsAccepted() => Assert.NotNull(new TestWorld(deviceOptions: new DeviceOptions(1)));
    [Fact] public void Constructor_CustomChallengeLifetime_IsReported() => Assert.Equal(TimeSpan.FromSeconds(5), new DeviceOptions(5, TimeSpan.FromSeconds(5)).EffectiveChallengeLifetime);

    // ---- ApproveDeviceAsync ----
    [Fact]
    public async Task ApproveDeviceAsync_AdministratorApprovesAPendingDevice_StampsTheApprovalTime()
    {
        Phone phone = _world.AddPhone(approved: false);
        _world.Clock.Advance(TimeSpan.FromMinutes(5));
        Device approved = await _world.DeviceService.ApproveDeviceAsync(_world.AdminActor, phone.Device.Id, CancellationToken.None);
        Assert.Equal(DeviceStatus.Approved, approved.Status);
        Device stored = await StoredAsync(phone.Device.Id);
        Assert.Equal(DeviceStatus.Approved, stored.Status);
        Assert.Equal(_world.Clock.GetUtcNow(), stored.ApprovedAt);
    }

    [Fact] public async Task ApproveDeviceAsync_InstructorCannotApproveTheirOwnDevice() { Phone phone = _world.AddPhone(approved: false); await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.ApproveDeviceAsync(phone.Actor, phone.Device.Id, CancellationToken.None)); Assert.Equal(DeviceStatus.Pending, (await StoredAsync(phone.Device.Id)).Status); }
    [Fact] public async Task ApproveDeviceAsync_AdministratorWithoutManageDevices_IsForbidden() { Phone phone = _world.AddPhone(approved: false); Actor narrow = TestWorld.ActorFor(_world.AddAdmin("admin.rooms", PermissionCodes.ManageRooms)); await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.ApproveDeviceAsync(narrow, phone.Device.Id, CancellationToken.None)); }
    [Fact] public async Task ApproveDeviceAsync_UnknownDevice_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.DeviceService.ApproveDeviceAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));

    [Fact]
    public async Task ApproveDeviceAsync_AlreadyApproved_IsANoOpAndKeepsTheOriginalTimestamp()
    {
        Phone phone = _world.AddPhone(approved: true);
        _world.Clock.Advance(TimeSpan.FromDays(1));
        await _world.DeviceService.ApproveDeviceAsync(_world.AdminActor, phone.Device.Id, CancellationToken.None);
        Assert.Equal(TestWorld.Start, (await StoredAsync(phone.Device.Id)).ApprovedAt);
    }

    [Fact] public async Task ApproveDeviceAsync_RevokedDevice_CanNeverBeApproved() { Phone phone = _world.AddDeviceFor(_world.AddInstructor(), approved: false, revoked: true); await Assert.ThrowsAsync<InvalidStateException>(() => _world.DeviceService.ApproveDeviceAsync(_world.AdminActor, phone.Device.Id, CancellationToken.None)); Assert.Equal(DeviceStatus.Revoked, (await StoredAsync(phone.Device.Id)).Status); }

    // ---- RevokeDeviceAsync ----
    [Fact] public async Task RevokeDeviceAsync_OwnerRevokesTheirOwnDevice() { Phone phone = _world.AddPhone(); await _world.DeviceService.RevokeDeviceAsync(phone.Actor, phone.Device.Id, CancellationToken.None); Assert.Equal(DeviceStatus.Revoked, (await StoredAsync(phone.Device.Id)).Status); }
    [Fact] public async Task RevokeDeviceAsync_AdministratorRevokesAnyDevice() { Phone phone = _world.AddPhone(); await _world.DeviceService.RevokeDeviceAsync(_world.AdminActor, phone.Device.Id, CancellationToken.None); Assert.Equal(DeviceStatus.Revoked, (await StoredAsync(phone.Device.Id)).Status); }

    [Fact]
    public async Task RevokeDeviceAsync_AnotherInstructor_GetsNotFoundAndTheDeviceSurvives()
    {
        Phone victim = _world.AddPhone("dr.victim");
        Phone attacker = _world.AddPhone("dr.attacker");
        await Assert.ThrowsAsync<NotFoundException>(() => _world.DeviceService.RevokeDeviceAsync(attacker.Actor, victim.Device.Id, CancellationToken.None));
        Assert.Equal(DeviceStatus.Approved, (await StoredAsync(victim.Device.Id)).Status);
    }

    [Fact] public async Task RevokeDeviceAsync_AdministratorWithoutManageDevices_CannotTouchSomeoneElsesDevice() { Phone phone = _world.AddPhone(); Actor narrow = TestWorld.ActorFor(_world.AddAdmin("admin.rooms", PermissionCodes.ManageRooms)); await Assert.ThrowsAsync<NotFoundException>(() => _world.DeviceService.RevokeDeviceAsync(narrow, phone.Device.Id, CancellationToken.None)); }
    [Fact] public async Task RevokeDeviceAsync_UnknownDevice_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.DeviceService.RevokeDeviceAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task RevokeDeviceAsync_CalledTwice_IsIdempotent() { Phone phone = _world.AddPhone(); await _world.DeviceService.RevokeDeviceAsync(phone.Actor, phone.Device.Id, CancellationToken.None); await _world.DeviceService.RevokeDeviceAsync(phone.Actor, phone.Device.Id, CancellationToken.None); Assert.Equal(DeviceStatus.Revoked, (await StoredAsync(phone.Device.Id)).Status); }
    [Fact] public async Task RevokeDeviceAsync_PendingDevice_CanBeRevoked() { Phone phone = _world.AddPhone(approved: false); await _world.DeviceService.RevokeDeviceAsync(phone.Actor, phone.Device.Id, CancellationToken.None); Assert.Equal(DeviceStatus.Revoked, (await StoredAsync(phone.Device.Id)).Status); }

    [Fact]
    public async Task RevokeDeviceAsync_RevokedDevice_CanNoLongerGetChallenges()
    {
        Phone phone = _world.AddPhone();
        await _world.DeviceService.RevokeDeviceAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None));
    }

    // ---- ListDevicesAsync ----
    [Fact]
    public async Task ListDevicesAsync_WithoutFilters_ReturnsEveryDevice()
    {
        _world.AddPhone("dr.a"); _world.AddPhone("dr.b", approved: false);
        Assert.Equal(2, (await _world.DeviceService.ListDevicesAsync(_world.AdminActor, null, null, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task ListDevicesAsync_FilteredByStatus_ReturnsOnlyThatStatus()
    {
        _world.AddPhone("dr.a"); _world.AddPhone("dr.b", approved: false);
        IReadOnlyList<Device> pending = await _world.DeviceService.ListDevicesAsync(_world.AdminActor, DeviceStatus.Pending, null, CancellationToken.None);
        Assert.Equal(DeviceStatus.Pending, Assert.Single(pending).Status);
    }

    [Fact]
    public async Task ListDevicesAsync_FilteredByInstructor_ReturnsOnlyTheirs()
    {
        Phone first = _world.AddPhone("dr.a"); _world.AddPhone("dr.b");
        Assert.Equal(first.Device.Id, Assert.Single(await _world.DeviceService.ListDevicesAsync(_world.AdminActor, null, first.Owner.Id, CancellationToken.None)).Id);
    }

    [Fact] public async Task ListDevicesAsync_FilterMatchingNothing_ReturnsAnEmptyList() { _world.AddPhone(); Assert.Empty(await _world.DeviceService.ListDevicesAsync(_world.AdminActor, DeviceStatus.Revoked, null, CancellationToken.None)); }
    [Fact] public async Task ListDevicesAsync_Instructor_IsForbidden() { Phone phone = _world.AddPhone(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.ListDevicesAsync(phone.Actor, null, null, CancellationToken.None)); }

    // ---- ListMyDevicesAsync ----
    [Fact]
    public async Task ListMyDevicesAsync_ReturnsOnlyTheCallersDevices()
    {
        Phone mine = _world.AddPhone("dr.mine"); _world.AddPhone("dr.other");
        Assert.Equal(mine.Device.Id, Assert.Single(await _world.DeviceService.ListMyDevicesAsync(mine.Actor, CancellationToken.None)).Id);
    }

    [Fact] public async Task ListMyDevicesAsync_Administrator_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.ListMyDevicesAsync(_world.AdminActor, CancellationToken.None));
    [Fact] public async Task ListMyDevicesAsync_InstructorWithoutDevices_GetsAnEmptyList() => Assert.Empty(await _world.DeviceService.ListMyDevicesAsync(TestWorld.ActorFor(_world.AddInstructor()), CancellationToken.None));
    [Fact] public async Task ListMyDevicesAsync_IncludesRevokedDevices() { Instructor owner = _world.AddInstructor(); _world.AddDeviceFor(owner, revoked: true); Assert.Single(await _world.DeviceService.ListMyDevicesAsync(TestWorld.ActorFor(owner), CancellationToken.None)); }
    [Fact] public async Task ListMyDevicesAsync_ShowsEveryLifecycleState() { Instructor owner = _world.AddInstructor(); _world.AddDeviceFor(owner, approved: false); _world.AddDeviceFor(owner); _world.AddDeviceFor(owner, revoked: true); Assert.Equal(3, (await _world.DeviceService.ListMyDevicesAsync(TestWorld.ActorFor(owner), CancellationToken.None)).Select(device => device.Status).Distinct().Count()); }

    // ---- PurgeExpiredChallengesAsync ----
    [Fact] public async Task PurgeExpiredChallengesAsync_NothingStored_ReturnsZero() => Assert.Equal(0, await _world.DeviceService.PurgeExpiredChallengesAsync(CancellationToken.None));

    [Fact]
    public async Task PurgeExpiredChallengesAsync_ChallengeExpiredOverAnHourAgo_IsDeleted()
    {
        Phone phone = _world.AddPhone();
        await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromSeconds(60) + TimeSpan.FromHours(1) + TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, await _world.DeviceService.PurgeExpiredChallengesAsync(CancellationToken.None));
        Assert.Equal(0, _world.Challenges.Count);
    }

    [Fact]
    public async Task PurgeExpiredChallengesAsync_ExactlyOneHourAfterExpiry_IsStillKept()
    {
        Phone phone = _world.AddPhone();
        await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromSeconds(60) + TimeSpan.FromHours(1));
        Assert.Equal(0, await _world.DeviceService.PurgeExpiredChallengesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task PurgeExpiredChallengesAsync_UnexpiredChallenge_IsKept()
    {
        Phone phone = _world.AddPhone();
        await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        Assert.Equal(0, await _world.DeviceService.PurgeExpiredChallengesAsync(CancellationToken.None));
        Assert.Equal(1, _world.Challenges.Count);
    }

    [Fact]
    public async Task PurgeExpiredChallengesAsync_RunTwice_SecondRunDeletesNothing()
    {
        Phone phone = _world.AddPhone();
        for (int index = 0; index < 3; index++) await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(3, await _world.DeviceService.PurgeExpiredChallengesAsync(CancellationToken.None));
        Assert.Equal(0, await _world.DeviceService.PurgeExpiredChallengesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task PurgeExpiredChallengesAsync_MixedAges_DeletesOnlyTheOldOnes()
    {
        Phone phone = _world.AddPhone();
        await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromHours(3));
        await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        Assert.Equal(1, await _world.DeviceService.PurgeExpiredChallengesAsync(CancellationToken.None));
        Assert.Equal(1, _world.Challenges.Count);
    }
}
