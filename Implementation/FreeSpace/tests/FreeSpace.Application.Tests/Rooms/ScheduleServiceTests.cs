using FreeSpace.Application.Common;
using FreeSpace.Application.Rooms;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Rooms;

public sealed class ScheduleServiceAddSlotTests
{
    private static readonly DateOnly From = new(2026, 9, 1);
    private static readonly DateOnly To = new(2026, 12, 31);
    private readonly TestWorld _world = new();

    private ScheduleSlotData Slot(Guid roomId, DayOfWeek day = DayOfWeek.Monday, string start = "08:00", string end = "10:00", string? course = "CS101")
        => new(roomId, day, TimeOnly.Parse(start), TimeOnly.Parse(end), course, From, To);

    [Fact]
    public async Task AddSlotAsync_ValidSlot_IsStoredWithAllFields()
    {
        LectureHall hall = _world.AddHall();
        ScheduleSlot slot = await _world.ScheduleService.AddSlotAsync(_world.AdminActor, Slot(hall.Id), CancellationToken.None);
        ScheduleSlot stored = (await _world.Schedule.FindByIdAsync(slot.Id, CancellationToken.None))!;
        Assert.Equal(hall.Id, stored.RoomId);
        Assert.Equal(DayOfWeek.Monday, stored.DayOfWeek);
        Assert.Equal(120, stored.DurationMinutes());
        Assert.Equal("CS101", stored.CourseCode);
    }

    [Theory]
    [InlineData("09:59", "11:00")]
    [InlineData("07:00", "08:01")]
    [InlineData("08:30", "09:30")]
    [InlineData("07:00", "11:00")]
    [InlineData("08:00", "10:00")]
    public async Task AddSlotAsync_OverlappingTheExistingMondaySlot_Conflicts(string start, string end)
    {
        LectureHall hall = _world.AddHall();
        await _world.ScheduleService.AddSlotAsync(_world.AdminActor, Slot(hall.Id), CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() => _world.ScheduleService.AddSlotAsync(_world.AdminActor, Slot(hall.Id, start: start, end: end, course: "CS202"), CancellationToken.None));
    }

    [Theory]
    [InlineData("10:00", "12:00")]
    [InlineData("06:00", "08:00")]
    public async Task AddSlotAsync_SlotsThatOnlyTouch_DoNotConflict(string start, string end)
    {
        LectureHall hall = _world.AddHall();
        await _world.ScheduleService.AddSlotAsync(_world.AdminActor, Slot(hall.Id), CancellationToken.None);
        Assert.NotNull(await _world.ScheduleService.AddSlotAsync(_world.AdminActor, Slot(hall.Id, start: start, end: end), CancellationToken.None));
    }
}

public sealed class ScheduleServiceAddSlotGuardTests
{
    private readonly TestWorld _world = new();

    private ScheduleSlotData Slot(Guid roomId, string? course = "CS101")
        => new(roomId, DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(10, 0), course, new DateOnly(2026, 9, 1), new DateOnly(2026, 12, 31));

    [Fact] public async Task AddSlotAsync_WithoutACourseCode_IsAllowed() => Assert.Null((await _world.ScheduleService.AddSlotAsync(_world.AdminActor, Slot(_world.AddHall().Id, null), CancellationToken.None)).CourseCode);
    [Fact] public async Task AddSlotAsync_UnknownRoom_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.ScheduleService.AddSlotAsync(_world.AdminActor, Slot(Guid.CreateVersion7()), CancellationToken.None));
    [Fact] public async Task AddSlotAsync_WithoutManageRooms_IsForbidden() { LectureHall hall = _world.AddHall(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.ScheduleService.AddSlotAsync(TestWorld.ActorFor(_world.AddInstructor()), Slot(hall.Id), CancellationToken.None)); }
    [Fact] public async Task AddSlotAsync_AdministratorWithOnlyViewRooms_IsForbidden() { LectureHall hall = _world.AddHall(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.ScheduleService.AddSlotAsync(TestWorld.ActorFor(_world.AddAdmin("admin.view", PermissionCodes.ViewRooms)), Slot(hall.Id), CancellationToken.None)); }
    [Fact] public async Task AddSlotAsync_NullData_Throws() => Assert.Equal("data", await TestData.ValidationParameterAsync(() => _world.ScheduleService.AddSlotAsync(_world.AdminActor, null!, CancellationToken.None)));
    [Fact] public async Task AddSlotAsync_EmptyRoomId_IsRejectedAsInvalidInput() => Assert.Equal("roomId", await TestData.ValidationParameterAsync(() => _world.ScheduleService.AddSlotAsync(_world.AdminActor, Slot(Guid.Empty), CancellationToken.None)));
}

public sealed class ScheduleServiceAddSlotRulesTests
{
    private readonly TestWorld _world = new();

    private static ScheduleSlotData Slot(Guid roomId, DayOfWeek day = DayOfWeek.Monday, string start = "08:00", string end = "10:00", string? course = "CS101", DateOnly? from = null, DateOnly? to = null)
        => new(roomId, day, TimeOnly.Parse(start), TimeOnly.Parse(end), course, from ?? new DateOnly(2026, 9, 1), to ?? new DateOnly(2026, 12, 31));

    private async Task<ScheduleSlot> AddAsync(ScheduleSlotData data) => await _world.ScheduleService.AddSlotAsync(_world.AdminActor, data, CancellationToken.None);

    [Fact]
    public async Task AddSlotAsync_SameTimeOnAnotherWeekday_DoesNotConflict()
    {
        LectureHall hall = _world.AddHall();
        await AddAsync(Slot(hall.Id));
        Assert.NotNull(await AddAsync(Slot(hall.Id, DayOfWeek.Tuesday)));
    }

    [Fact]
    public async Task AddSlotAsync_SameTimeInAnotherRoom_DoesNotConflict()
    {
        await AddAsync(Slot(_world.AddHall("A-1").Id));
        Assert.NotNull(await AddAsync(Slot(_world.AddHall("A-2").Id)));
    }

    [Fact]
    public async Task AddSlotAsync_DisjointDateRanges_DoNotConflict()
    {
        LectureHall hall = _world.AddHall();
        await AddAsync(Slot(hall.Id, from: new DateOnly(2026, 9, 1), to: new DateOnly(2026, 10, 31)));
        Assert.NotNull(await AddAsync(Slot(hall.Id, from: new DateOnly(2026, 11, 1), to: new DateOnly(2026, 12, 31))));
    }

    [Fact]
    public async Task AddSlotAsync_DateRangesSharingASingleDay_Conflict()
    {
        LectureHall hall = _world.AddHall();
        await AddAsync(Slot(hall.Id, from: new DateOnly(2026, 9, 1), to: new DateOnly(2026, 10, 31)));
        ConflictException clash = await Assert.ThrowsAsync<ConflictException>(() => AddAsync(Slot(hall.Id, from: new DateOnly(2026, 10, 31), to: new DateOnly(2026, 12, 31))));
        Assert.Contains("08:00-10:00", clash.Message);
    }

    [Fact]
    public async Task AddSlotAsync_EndNotAfterStart_IsRejected()
    {
        LectureHall hall = _world.AddHall();
        Assert.Equal("endTime", await TestData.ValidationParameterAsync(() => AddAsync(Slot(hall.Id, start: "10:00", end: "10:00"))));
        Assert.Equal("endTime", await TestData.ValidationParameterAsync(() => AddAsync(Slot(hall.Id, start: "10:00", end: "09:00"))));
    }

    [Fact]
    public async Task AddSlotAsync_TimeWithSeconds_IsRejected() => Assert.Equal("startTime", await TestData.ValidationParameterAsync(() => AddAsync(Slot(_world.AddHall().Id, start: "08:00:30"))));

    [Fact]
    public async Task AddSlotAsync_EffectiveToBeforeFrom_IsRejected() => Assert.Equal("effectiveTo", await TestData.ValidationParameterAsync(() => AddAsync(Slot(_world.AddHall().Id, from: new DateOnly(2026, 12, 31), to: new DateOnly(2026, 9, 1)))));

    [Fact]
    public async Task AddSlotAsync_InvalidDay_IsRejected() => Assert.Equal("dayOfWeek", await TestData.ValidationParameterAsync(() => AddAsync(Slot(_world.AddHall().Id, (DayOfWeek)9))));

    [Fact]
    public async Task AddSlotAsync_CourseCodeLongerThanThirtyTwoCharacters_IsRejected() => Assert.Equal("courseCode", await TestData.ValidationParameterAsync(() => AddAsync(Slot(_world.AddHall().Id, course: new string('C', 33)))));

    [Fact]
    public async Task AddSlotAsync_InvalidSlotForAnUnknownRoom_ReportsTheValidationErrorFirst() => Assert.Equal("endTime", await TestData.ValidationParameterAsync(() => AddAsync(Slot(Guid.CreateVersion7(), start: "10:00", end: "09:00"))));
}

public sealed class ScheduleServiceDeleteSlotTests
{
    private readonly TestWorld _world = new();

    private async Task<ScheduleSlot> AddAsync(Guid roomId) => await _world.ScheduleService.AddSlotAsync(_world.AdminActor,
        new ScheduleSlotData(roomId, DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(10, 0), "CS101", new DateOnly(2026, 9, 1), new DateOnly(2026, 12, 31)), CancellationToken.None);

    [Fact]
    public async Task DeleteSlotAsync_ExistingSlot_IsRemoved()
    {
        ScheduleSlot slot = await AddAsync(_world.AddHall().Id);
        await _world.ScheduleService.DeleteSlotAsync(_world.AdminActor, slot.Id, CancellationToken.None);
        Assert.Null(await _world.Schedule.FindByIdAsync(slot.Id, CancellationToken.None));
    }

    [Fact] public async Task DeleteSlotAsync_UnknownSlot_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.ScheduleService.DeleteSlotAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task DeleteSlotAsync_WithoutManageRooms_IsForbiddenAndTheSlotSurvives() { ScheduleSlot slot = await AddAsync(_world.AddHall().Id); await Assert.ThrowsAsync<ForbiddenException>(() => _world.ScheduleService.DeleteSlotAsync(TestWorld.ActorFor(_world.AddInstructor()), slot.Id, CancellationToken.None)); Assert.NotNull(await _world.Schedule.FindByIdAsync(slot.Id, CancellationToken.None)); }
    [Fact] public async Task DeleteSlotAsync_SecondDelete_ThrowsNotFound() { ScheduleSlot slot = await AddAsync(_world.AddHall().Id); await _world.ScheduleService.DeleteSlotAsync(_world.AdminActor, slot.Id, CancellationToken.None); await Assert.ThrowsAsync<NotFoundException>(() => _world.ScheduleService.DeleteSlotAsync(_world.AdminActor, slot.Id, CancellationToken.None)); }
    [Fact] public async Task DeleteSlotAsync_EmptyGuid_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.ScheduleService.DeleteSlotAsync(_world.AdminActor, Guid.Empty, CancellationToken.None));

    [Fact]
    public async Task DeleteSlotAsync_FreesTheTimeForANewSlot()
    {
        LectureHall hall = _world.AddHall();
        ScheduleSlot slot = await AddAsync(hall.Id);
        await _world.ScheduleService.DeleteSlotAsync(_world.AdminActor, slot.Id, CancellationToken.None);
        Assert.NotNull(await AddAsync(hall.Id));
    }
}

public sealed class ScheduleServiceListSlotsTests
{
    private readonly TestWorld _world = new();

    private async Task AddAsync(Guid roomId, DayOfWeek day, string start, string from = "2026-09-01", string to = "2026-12-31")
        => await _world.ScheduleService.AddSlotAsync(_world.AdminActor, new ScheduleSlotData(roomId, day, TimeOnly.Parse(start), TimeOnly.Parse(start).AddHours(1), start, DateOnly.Parse(from), DateOnly.Parse(to)), CancellationToken.None);

    private Actor Viewer => TestWorld.ActorFor(_world.AddInstructor("dr.viewer"));

    [Fact]
    public async Task ListSlotsAsync_IsOrderedByIsoWeekdayWithSundayLast_ThenByStartTime()
    {
        Guid room = _world.AddHall().Id;
        await AddAsync(room, DayOfWeek.Sunday, "08:00");
        await AddAsync(room, DayOfWeek.Monday, "13:00");
        await AddAsync(room, DayOfWeek.Monday, "08:00");
        await AddAsync(room, DayOfWeek.Saturday, "09:00");
        IReadOnlyList<ScheduleSlot> slots = await _world.ScheduleService.ListSlotsAsync(Viewer, null, CancellationToken.None);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Monday, DayOfWeek.Saturday, DayOfWeek.Sunday], slots.Select(slot => slot.DayOfWeek).ToArray());
        Assert.Equal(new TimeOnly(8, 0), slots[0].StartTime);
    }

    [Fact]
    public async Task ListSlotsAsync_FilteredByRoom_ReturnsOnlyThatRoom()
    {
        Guid first = _world.AddHall("A-1").Id;
        Guid second = _world.AddHall("A-2").Id;
        await AddAsync(first, DayOfWeek.Monday, "08:00");
        await AddAsync(second, DayOfWeek.Monday, "08:00");
        Assert.Equal(first, Assert.Single(await _world.ScheduleService.ListSlotsAsync(Viewer, first, CancellationToken.None)).RoomId);
    }

    [Fact]
    public async Task ListSlotsAsync_WithoutFilter_ReturnsEveryRoomsSlots()
    {
        await AddAsync(_world.AddHall("A-1").Id, DayOfWeek.Monday, "08:00");
        await AddAsync(_world.AddHall("A-2").Id, DayOfWeek.Monday, "08:00");
        Assert.Equal(2, (await _world.ScheduleService.ListSlotsAsync(Viewer, null, CancellationToken.None)).Count);
    }

    [Fact] public async Task ListSlotsAsync_NothingScheduled_ReturnsAnEmptyList() => Assert.Empty(await _world.ScheduleService.ListSlotsAsync(Viewer, null, CancellationToken.None));
    [Fact] public async Task ListSlotsAsync_UnknownRoomFilter_ReturnsAnEmptyList() => Assert.Empty(await _world.ScheduleService.ListSlotsAsync(Viewer, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task ListSlotsAsync_WithoutViewRooms_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.ScheduleService.ListSlotsAsync(TestWorld.ActorFor(_world.AddInstructor("dr.blind", true, PermissionCodes.CheckIn)), null, CancellationToken.None));

    [Fact]
    public async Task ListSlotsAsync_SameDayAndTime_AreOrderedByEffectiveFrom()
    {
        Guid room = _world.AddHall().Id;
        await AddAsync(room, DayOfWeek.Monday, "08:00", from: "2026-11-01", to: "2026-12-31");
        await AddAsync(room, DayOfWeek.Monday, "08:00", from: "2026-09-01", to: "2026-10-31");
        IReadOnlyList<ScheduleSlot> slots = await _world.ScheduleService.ListSlotsAsync(Viewer, room, CancellationToken.None);
        Assert.Equal([new DateOnly(2026, 9, 1), new DateOnly(2026, 11, 1)], slots.Select(slot => slot.EffectiveFrom).ToArray());
    }
}
