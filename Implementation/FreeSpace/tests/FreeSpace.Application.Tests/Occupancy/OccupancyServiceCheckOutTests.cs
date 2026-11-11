using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Application.Occupancy;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Occupancy;

public sealed class OccupancyServiceCheckOutTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task CheckOutAsync_ActiveSession_ClosesItManuallyNowFreesTheRoomAndAnnouncesIt()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(phone, hall);
        _world.Clock.Advance(TimeSpan.FromMinutes(20));
        EventProbe probe = _world.ProbeEvents();

        OccupancySession closed = await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);

        Assert.Equal(CheckOutType.Manual, closed.CheckOutType);
        Assert.Equal(_world.Clock.GetUtcNow(), closed.CheckOutTime);
        Assert.Equal(20, closed.ActualMinutes());
        Assert.Equal(RoomStatus.Available, (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.Status);
        Assert.Equal(RoomStatus.Available, Assert.Single(await probe.StopAndReadAsync()).Status);
    }

    [Fact] public async Task CheckOutAsync_NotCheckedIn_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.OccupancyService.CheckOutAsync(TestWorld.ActorFor(_world.AddInstructor()), CancellationToken.None));
    [Fact] public async Task CheckOutAsync_Administrator_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.OccupancyService.CheckOutAsync(_world.AdminActor, CancellationToken.None));

    [Fact]
    public async Task CheckOutAsync_AfterTheCheckInPermissionWasRevoked_StillWorks_SoNobodyIsTrappedInARoom()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(phone, hall);
        Actor demoted = new(phone.Owner.Id, UserType.Instructor, new HashSet<string> { PermissionCodes.ViewRooms });
        Assert.NotNull(await _world.OccupancyService.CheckOutAsync(demoted, CancellationToken.None));
    }

    [Fact]
    public async Task CheckOutAsync_SecondCall_ThrowsNotFound()
    {
        Phone phone = _world.AddPhone();
        await _world.CheckInAsync(phone, _world.AddHall());
        await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);
        await Assert.ThrowsAsync<NotFoundException>(() => _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None));
    }

    [Fact]
    public async Task CheckOutAsync_AfterTheTimerAlreadyClosedTheSession_ThrowsNotFoundAndKeepsTheAutoRecord()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall(defaultMinutes: 30);
        await _world.CheckInAsync(phone, hall);
        _world.Clock.Advance(TimeSpan.FromMinutes(31));
        await _world.Scheduler.TickAsync(CancellationToken.None);
        await Assert.ThrowsAsync<NotFoundException>(() => _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None));
        Assert.Equal(CheckOutType.Auto, Assert.Single(_world.Occupancy.All).CheckOutType);
    }

    [Fact]
    public async Task CheckOutAsync_WhenTheTimerWinsTheRaceBetweenLookupAndClose_ThrowsNotFoundWithoutAnnouncingTwice()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall(defaultMinutes: 30);
        await _world.CheckInAsync(phone, hall);
        _world.Clock.Advance(TimeSpan.FromMinutes(31));
        RacingOccupancyRepository racing = new(_world.Occupancy);
        OccupancyService racingService = new(_world.DeviceService, _world.Rooms, racing, _world.Publisher, _world.Clock);
        racing.AfterFindActiveByInstructor = session => racingService.AutoCheckoutAsync(session, CancellationToken.None);
        EventProbe probe = _world.ProbeEvents();

        await Assert.ThrowsAsync<NotFoundException>(() => racingService.CheckOutAsync(phone.Actor, CancellationToken.None));

        Assert.Equal(1, (await probe.StopAndReadAsync()).Count);
        Assert.Equal(CheckOutType.Auto, Assert.Single(_world.Occupancy.All).CheckOutType);
    }

    [Fact]
    public async Task CheckOutAsync_FreesTheRoomForTheNextInstructorImmediately()
    {
        Phone first = _world.AddPhone("dr.first");
        Phone second = _world.AddPhone("dr.second");
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(first, hall);
        await _world.OccupancyService.CheckOutAsync(first.Actor, CancellationToken.None);
        Assert.Equal(hall.Id, (await _world.CheckInAsync(second, hall)).RoomId);
    }

    [Fact]
    public async Task CheckOutAsync_OnlyTheCallersSessionIsClosed()
    {
        Phone first = _world.AddPhone("dr.first");
        Phone second = _world.AddPhone("dr.second");
        await _world.CheckInAsync(first, _world.AddHall("A-101"));
        await _world.CheckInAsync(second, _world.AddHall("A-102"));
        await _world.OccupancyService.CheckOutAsync(first.Actor, CancellationToken.None);
        Assert.Equal(1, _world.Occupancy.All.Count(session => session.IsActive()));
    }

    [Fact]
    public async Task CheckOutAsync_ImmediatelyAfterCheckIn_RecordsZeroMinutes()
    {
        Phone phone = _world.AddPhone();
        await _world.CheckInAsync(phone, _world.AddHall());
        Assert.Equal(0, (await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None)).ActualMinutes());
    }
}

public sealed class OccupancyServiceAutoCheckoutTests
{
    private readonly TestWorld _world = new();

    private (Room Room, Instructor Instructor, OccupancySession Session) Occupied(int minutes = 30)
    {
        LectureHall hall = _world.AddHall();
        Instructor instructor = _world.AddInstructor();
        return (hall, instructor, _world.SeedSession(hall, instructor, minutes));
    }

    [Fact]
    public async Task AutoCheckoutAsync_BeforeTheExpectedEnd_DoesNothing()
    {
        (Room room, _, OccupancySession session) = Occupied();
        _world.Clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromMilliseconds(1));
        Assert.False(await _world.OccupancyService.AutoCheckoutAsync(session, CancellationToken.None));
        Assert.Equal(RoomStatus.Occupied, (await _world.Rooms.FindByIdAsync(room.Id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task AutoCheckoutAsync_ExactlyAtTheExpectedEnd_ClosesIt()
    {
        (_, _, OccupancySession session) = Occupied();
        _world.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.True(await _world.OccupancyService.AutoCheckoutAsync(session, CancellationToken.None));
    }

    [Fact]
    public async Task AutoCheckoutAsync_LongAfterTheExpectedEnd_StillRecordsTheExpectedEndAsTheCheckOutTime()
    {
        (_, _, OccupancySession session) = Occupied();
        _world.Clock.Advance(TimeSpan.FromHours(5));
        await _world.OccupancyService.AutoCheckoutAsync(session, CancellationToken.None);
        OccupancySession stored = Assert.Single(_world.Occupancy.All);
        Assert.Equal(CheckOutType.Auto, stored.CheckOutType);
        Assert.Equal(session.ExpectedEndTime, stored.CheckOutTime);
        Assert.Equal(30, stored.ActualMinutes());
    }

    [Fact]
    public async Task AutoCheckoutAsync_FreesTheRoomAndAnnouncesIt()
    {
        (Room room, _, OccupancySession session) = Occupied();
        _world.Clock.Advance(TimeSpan.FromMinutes(31));
        EventProbe probe = _world.ProbeEvents();
        await _world.OccupancyService.AutoCheckoutAsync(session, CancellationToken.None);
        Assert.Equal(RoomStatus.Available, (await _world.Rooms.FindByIdAsync(room.Id, CancellationToken.None))!.Status);
        Assert.Equal(room.Code, Assert.Single(await probe.StopAndReadAsync()).RoomCode);
    }

    [Fact]
    public async Task AutoCheckoutAsync_RunTwice_IsIdempotentAndAnnouncesOnce()
    {
        (_, _, OccupancySession session) = Occupied();
        _world.Clock.Advance(TimeSpan.FromMinutes(31));
        EventProbe probe = _world.ProbeEvents();
        Assert.True(await _world.OccupancyService.AutoCheckoutAsync(session, CancellationToken.None));
        Assert.False(await _world.OccupancyService.AutoCheckoutAsync(session, CancellationToken.None));
        Assert.Equal(1, (await probe.StopAndReadAsync()).Count);
    }

    [Fact]
    public async Task AutoCheckoutAsync_StaleCopyOfASessionThatWasClosedManually_ChangesNothing()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall(defaultMinutes: 30);
        OccupancySession stale = await _world.CheckInAsync(phone, hall);
        _world.Clock.Advance(TimeSpan.FromMinutes(31));
        await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);
        Assert.False(await _world.OccupancyService.AutoCheckoutAsync(stale, CancellationToken.None));
        Assert.Equal(CheckOutType.Manual, Assert.Single(_world.Occupancy.All).CheckOutType);
    }

    [Fact]
    public async Task AutoCheckoutAsync_StaleSession_MustNotFreeTheRoomSomeoneElseOccupiesNow()
    {
        Phone first = _world.AddPhone("dr.first");
        Phone second = _world.AddPhone("dr.second");
        LectureHall hall = _world.AddHall(defaultMinutes: 30);
        OccupancySession stale = await _world.CheckInAsync(first, hall);
        _world.Clock.Advance(TimeSpan.FromMinutes(31));
        await _world.OccupancyService.CheckOutAsync(first.Actor, CancellationToken.None);
        await _world.CheckInAsync(second, hall);
        Assert.False(await _world.OccupancyService.AutoCheckoutAsync(stale, CancellationToken.None));
        Assert.Equal(RoomStatus.Occupied, (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.Status);
    }

    [Fact] public async Task AutoCheckoutAsync_NullSession_Throws() => Assert.Equal("session", await TestData.ValidationParameterAsync(() => _world.OccupancyService.AutoCheckoutAsync(null!, CancellationToken.None)));

    [Fact]
    public async Task AutoCheckoutAsync_SessionWhoseRoomRowIsMissing_StillClosesWithoutAnnouncing_DefensiveBecauseTheSchemaRestrictsRoomDeletion()
    {
        (Room room, _, OccupancySession session) = Occupied();
        _world.Rooms.MarkAvailable(room.Id);
        await _world.Rooms.DeleteAsync(room.Id, CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromMinutes(31));
        EventProbe probe = _world.ProbeEvents();
        Assert.True(await _world.OccupancyService.AutoCheckoutAsync(session, CancellationToken.None));
        Assert.Empty(await probe.StopAndReadAsync());
    }
}

public sealed class OccupancyServiceForceCheckOutTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task ForceCheckOutAsync_CheckedInInstructor_IsClosedManuallyAndTheRoomIsFreed()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(phone, hall);
        Assert.True(await _world.OccupancyService.ForceCheckOutAsync(phone.Owner.Id, CancellationToken.None));
        Assert.Equal(CheckOutType.Manual, Assert.Single(_world.Occupancy.All).CheckOutType);
        Assert.Equal(RoomStatus.Available, (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.Status);
    }

    [Fact] public async Task ForceCheckOutAsync_InstructorNotCheckedIn_ReturnsFalse() => Assert.False(await _world.OccupancyService.ForceCheckOutAsync(_world.AddInstructor().Id, CancellationToken.None));
    [Fact] public async Task ForceCheckOutAsync_UnknownUserId_ReturnsFalse() => Assert.False(await _world.OccupancyService.ForceCheckOutAsync(Guid.CreateVersion7(), CancellationToken.None));

    [Fact]
    public async Task ForceCheckOutAsync_CalledTwice_SecondCallReturnsFalse()
    {
        Phone phone = _world.AddPhone();
        await _world.CheckInAsync(phone, _world.AddHall());
        await _world.OccupancyService.ForceCheckOutAsync(phone.Owner.Id, CancellationToken.None);
        Assert.False(await _world.OccupancyService.ForceCheckOutAsync(phone.Owner.Id, CancellationToken.None));
    }

    [Fact]
    public async Task ForceCheckOutAsync_LeavesOtherInstructorsUntouched()
    {
        Phone target = _world.AddPhone("dr.target");
        Phone bystander = _world.AddPhone("dr.bystander");
        await _world.CheckInAsync(target, _world.AddHall("A-101"));
        await _world.CheckInAsync(bystander, _world.AddHall("A-102"));
        await _world.OccupancyService.ForceCheckOutAsync(target.Owner.Id, CancellationToken.None);
        Assert.Equal(bystander.Owner.Id, Assert.Single(_world.Occupancy.All.Where(session => session.IsActive())).InstructorId);
    }

    [Fact]
    public async Task ForceCheckOutAsync_AnnouncesTheFreedRoom()
    {
        Phone phone = _world.AddPhone();
        await _world.CheckInAsync(phone, _world.AddHall());
        EventProbe probe = _world.ProbeEvents();
        await _world.OccupancyService.ForceCheckOutAsync(phone.Owner.Id, CancellationToken.None);
        Assert.Equal(RoomStatus.Available, Assert.Single(await probe.StopAndReadAsync()).Status);
    }
}

public sealed class OccupancyServiceQueryTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task GetActiveSessionAsync_NotCheckedIn_ReturnsNull() => Assert.Null(await _world.OccupancyService.GetActiveSessionAsync(TestWorld.ActorFor(_world.AddInstructor()), CancellationToken.None));

    [Fact]
    public async Task GetActiveSessionAsync_CheckedIn_ReturnsTheSessionAndItsRoom()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        OccupancySession session = await _world.CheckInAsync(phone, hall);
        (OccupancySession Session, Room Room)? active = await _world.OccupancyService.GetActiveSessionAsync(phone.Actor, CancellationToken.None);
        Assert.Equal(session.Id, active!.Value.Session.Id);
        Assert.Equal(hall.Code, active.Value.Room.Code);
    }

    [Fact] public async Task GetActiveSessionAsync_Administrator_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.OccupancyService.GetActiveSessionAsync(_world.AdminActor, CancellationToken.None));

    [Fact]
    public async Task GetActiveSessionAsync_AfterCheckOut_ReturnsNull()
    {
        Phone phone = _world.AddPhone();
        await _world.CheckInAsync(phone, _world.AddHall());
        await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);
        Assert.Null(await _world.OccupancyService.GetActiveSessionAsync(phone.Actor, CancellationToken.None));
    }

    [Fact]
    public async Task GetActiveSessionAsync_ReturnsOnlyTheCallersOwnSession()
    {
        Phone first = _world.AddPhone("dr.first");
        Phone second = _world.AddPhone("dr.second");
        await _world.CheckInAsync(first, _world.AddHall("A-101"));
        Assert.Null(await _world.OccupancyService.GetActiveSessionAsync(second.Actor, CancellationToken.None));
    }

    [Fact]
    public async Task GetActiveSessionAsync_SessionWhoseRoomVanished_ReturnsNullInsteadOfThrowing()
    {
        Instructor instructor = _world.AddInstructor();
        LectureHall hall = _world.AddHall();
        _world.SeedSession(hall, instructor);
        _world.Rooms.MarkAvailable(hall.Id);
        await _world.Rooms.DeleteAsync(hall.Id, CancellationToken.None);
        Assert.Null(await _world.OccupancyService.GetActiveSessionAsync(TestWorld.ActorFor(instructor), CancellationToken.None));
    }
}
