using FreeSpace.Application.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public sealed class PostgresScheduleSlotRepositoryAddTests : DatabaseTestBase
{
    [Fact]
    public async Task Add_Slot_RoundTripsEveryField()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = new(Guid.CreateVersion7(), room.Id, DayOfWeek.Wednesday, new TimeOnly(8, 30), new TimeOnly(10, 15), "CS-301",
            new DateOnly(2026, 9, 20), new DateOnly(2027, 1, 15));
        await Slots.AddAsync(slot, None);
        ScheduleSlot loaded = (await Slots.FindByIdAsync(slot.Id, None))!;
        Assert.Equal(room.Id, loaded.RoomId);
        Assert.Equal(DayOfWeek.Wednesday, loaded.DayOfWeek);
        Assert.Equal(new TimeOnly(8, 30), loaded.StartTime);
        Assert.Equal(new TimeOnly(10, 15), loaded.EndTime);
        Assert.Equal("CS-301", loaded.CourseCode);
        Assert.Equal(new DateOnly(2026, 9, 20), loaded.EffectiveFrom);
        Assert.Equal(new DateOnly(2027, 1, 15), loaded.EffectiveTo);
    }

    [Fact]
    public async Task Add_WithoutCourseCode_StoresNull()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id, course: null);
        await Slots.AddAsync(slot, None);
        Assert.Null((await Slots.FindByIdAsync(slot.Id, None))!.CourseCode);
    }

    [Fact]
    public async Task Add_CourseCodeOfMaximumLength_IsStoredInFull()
    {
        Room room = await SeedRoomAsync();
        string code = new('C', ScheduleSlot.MaximumCourseCodeLength);
        ScheduleSlot slot = Samples.Slot(room.Id, course: code);
        await Slots.AddAsync(slot, None);
        Assert.Equal(code, (await Slots.FindByIdAsync(slot.Id, None))!.CourseCode);
    }

    [Fact]
    public async Task Add_SlotSpanningTheWholeDay_IsAccepted()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = new(Guid.CreateVersion7(), room.Id, DayOfWeek.Monday, new TimeOnly(0, 0), new TimeOnly(23, 59), "ALLDAY", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 1));
        await Slots.AddAsync(slot, None);
        ScheduleSlot loaded = (await Slots.FindByIdAsync(slot.Id, None))!;
        Assert.Equal(new TimeOnly(0, 0), loaded.StartTime);
        Assert.Equal(new TimeOnly(23, 59), loaded.EndTime);
    }

    [Fact]
    public async Task Add_UnknownRoom_ThrowsNotFoundAndStoresNothing()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => Slots.AddAsync(Samples.Slot(Guid.CreateVersion7()), None));
        Assert.Empty(await Slots.ListAsync(null, None));
    }

    [Fact]
    public async Task Add_DuplicateSlotIdentifier_ThrowsConflict()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id);
        await Slots.AddAsync(slot, None);
        await Assert.ThrowsAsync<ConflictException>(() => Slots.AddAsync(slot, None));
        Assert.Equal(1, (await Slots.ListAsync(null, None)).Count);
    }

    [Fact]
    public async Task Add_OverlappingSlotInTheSameRoom_IsNotRejectedByStorage()
    {
        // Documented limitation: overlap rules live in the application layer; the table only guards each row's own invariants.
        Room room = await SeedRoomAsync();
        await Slots.AddAsync(Samples.Slot(room.Id, startHour: 10), None);
        await Slots.AddAsync(Samples.Slot(room.Id, startHour: 10), None);
        Assert.Equal(2, (await Slots.ListAsync(room.Id, None)).Count);
    }

    [Fact] public async Task Add_Null_ThrowsArgumentNull() => await Assert.ThrowsAsync<ArgumentNullException>(() => Slots.AddAsync(null!, None));
}

public sealed class PostgresScheduleSlotRepositoryAddDayTests : DatabaseTestBase
{
    [Theory]
    [InlineData(DayOfWeek.Monday)]
    [InlineData(DayOfWeek.Tuesday)]
    [InlineData(DayOfWeek.Wednesday)]
    [InlineData(DayOfWeek.Thursday)]
    [InlineData(DayOfWeek.Friday)]
    [InlineData(DayOfWeek.Saturday)]
    [InlineData(DayOfWeek.Sunday)]
    public async Task Add_EveryDayOfTheWeek_RoundTripsIncludingSunday(DayOfWeek day)
    {
        // .NET numbers Sunday 0, the schema uses ISO 1..7 with Sunday = 7; a wrong mapping violates the CHECK or shifts the day.
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id, day);
        await Slots.AddAsync(slot, None);
        Assert.Equal(day, (await Slots.FindByIdAsync(slot.Id, None))!.DayOfWeek);
    }
}

public sealed class PostgresScheduleSlotRepositoryFindTests : DatabaseTestBase
{
    [Fact]
    public async Task FindById_ExistingSlot_ReturnsIt()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id);
        await Slots.AddAsync(slot, None);
        Assert.Equal(slot.Id, (await Slots.FindByIdAsync(slot.Id, None))!.Id);
    }

    [Fact] public async Task FindById_Unknown_ReturnsNull() => Assert.Null(await Slots.FindByIdAsync(Guid.CreateVersion7(), None));
    [Fact] public async Task FindById_EmptyGuid_ReturnsNull() => Assert.Null(await Slots.FindByIdAsync(Guid.Empty, None));

    [Fact]
    public async Task FindById_AfterDeletion_ReturnsNull()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id);
        await Slots.AddAsync(slot, None);
        await Slots.DeleteAsync(slot.Id, None);
        Assert.Null(await Slots.FindByIdAsync(slot.Id, None));
    }

    [Fact]
    public async Task FindById_SundaySlot_IsReadBackAsSunday()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id, DayOfWeek.Sunday);
        await Slots.AddAsync(slot, None);
        ScheduleSlot loaded = (await Slots.FindByIdAsync(slot.Id, None))!;
        Assert.Equal(DayOfWeek.Sunday, loaded.DayOfWeek);
        Assert.Equal(7, loaded.IsoDayOfWeek);
    }

    [Fact]
    public async Task FindById_LoadedSlot_KnowsWhenItOccurs()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id, DayOfWeek.Monday, from: "2026-11-02", to: "2026-11-16");
        await Slots.AddAsync(slot, None);
        ScheduleSlot loaded = (await Slots.FindByIdAsync(slot.Id, None))!;
        Assert.True(loaded.OccursOn(new DateOnly(2026, 11, 2)));
        Assert.True(loaded.OccursOn(new DateOnly(2026, 11, 16)));
        Assert.False(loaded.OccursOn(new DateOnly(2026, 11, 23)));
    }
}

public sealed class PostgresScheduleSlotRepositoryListTests : DatabaseTestBase
{
    [Fact] public async Task List_NoSlots_ReturnsEmpty() => Assert.Empty(await Slots.ListAsync(null, None));

    [Fact]
    public async Task List_WithoutRoomFilter_ReturnsEveryRoomsSlots()
    {
        Room first = await SeedRoomAsync();
        Room second = await SeedRoomAsync();
        await Slots.AddAsync(Samples.Slot(first.Id), None);
        await Slots.AddAsync(Samples.Slot(second.Id), None);
        Assert.Equal(2, (await Slots.ListAsync(null, None)).Count);
    }

    [Fact]
    public async Task List_WithRoomFilter_ReturnsOnlyThatRoom()
    {
        Room first = await SeedRoomAsync();
        Room second = await SeedRoomAsync();
        await Slots.AddAsync(Samples.Slot(first.Id, DayOfWeek.Monday), None);
        await Slots.AddAsync(Samples.Slot(first.Id, DayOfWeek.Tuesday), None);
        await Slots.AddAsync(Samples.Slot(second.Id, DayOfWeek.Monday), None);
        IReadOnlyList<ScheduleSlot> listed = await Slots.ListAsync(first.Id, None);
        Assert.Equal(2, listed.Count);
        Assert.All(listed, slot => Assert.Equal(first.Id, slot.RoomId));
    }

    [Fact]
    public async Task List_UnknownRoomFilter_ReturnsEmpty()
    {
        Room room = await SeedRoomAsync();
        await Slots.AddAsync(Samples.Slot(room.Id), None);
        Assert.Empty(await Slots.ListAsync(Guid.CreateVersion7(), None));
    }

    [Fact]
    public async Task List_IsOrderedByWeekdayThenStartTime_WithSundayLast()
    {
        Room room = await SeedRoomAsync();
        await Slots.AddAsync(Samples.Slot(room.Id, DayOfWeek.Sunday, 8), None);
        await Slots.AddAsync(Samples.Slot(room.Id, DayOfWeek.Tuesday, 14), None);
        await Slots.AddAsync(Samples.Slot(room.Id, DayOfWeek.Monday, 16), None);
        await Slots.AddAsync(Samples.Slot(room.Id, DayOfWeek.Tuesday, 9), None);
        IReadOnlyList<ScheduleSlot> listed = await Slots.ListAsync(room.Id, None);
        Assert.Equal(new[] { (DayOfWeek.Monday, 16), (DayOfWeek.Tuesday, 9), (DayOfWeek.Tuesday, 14), (DayOfWeek.Sunday, 8) },
            listed.Select(slot => (slot.DayOfWeek, slot.StartTime.Hour)).ToArray());
    }

    [Fact]
    public async Task List_SameTimeDifferentTerms_AreOrderedByEffectiveFrom()
    {
        Room room = await SeedRoomAsync();
        await Slots.AddAsync(Samples.Slot(room.Id, from: "2027-02-01", to: "2027-06-01", course: "SPRING"), None);
        await Slots.AddAsync(Samples.Slot(room.Id, from: "2026-09-01", to: "2026-12-31", course: "FALL"), None);
        Assert.Equal(new[] { "FALL", "SPRING" }, (await Slots.ListAsync(room.Id, None)).Select(slot => slot.CourseCode).ToArray());
    }

    [Fact]
    public async Task List_AfterDelete_NoLongerContainsTheSlot()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot kept = Samples.Slot(room.Id, DayOfWeek.Monday);
        ScheduleSlot removed = Samples.Slot(room.Id, DayOfWeek.Friday);
        await Slots.AddAsync(kept, None);
        await Slots.AddAsync(removed, None);
        await Slots.DeleteAsync(removed.Id, None);
        Assert.Equal(new[] { kept.Id }, (await Slots.ListAsync(room.Id, None)).Select(slot => slot.Id).ToArray());
    }
}

public sealed class PostgresScheduleSlotRepositoryDeleteTests : DatabaseTestBase
{
    [Fact]
    public async Task Delete_ExistingSlot_ReturnsTrueAndRemovesIt()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id);
        await Slots.AddAsync(slot, None);
        Assert.True(await Slots.DeleteAsync(slot.Id, None));
        Assert.Empty(await Slots.ListAsync(null, None));
    }

    [Fact] public async Task Delete_Unknown_ReturnsFalse() => Assert.False(await Slots.DeleteAsync(Guid.CreateVersion7(), None));
    [Fact] public async Task Delete_EmptyGuid_ReturnsFalse() => Assert.False(await Slots.DeleteAsync(Guid.Empty, None));

    [Fact]
    public async Task Delete_SecondCall_ReturnsFalse()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id);
        await Slots.AddAsync(slot, None);
        await Slots.DeleteAsync(slot.Id, None);
        Assert.False(await Slots.DeleteAsync(slot.Id, None));
    }

    [Fact]
    public async Task Delete_OneSlot_LeavesTheRoomsOtherSlotsAlone()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot doomed = Samples.Slot(room.Id, DayOfWeek.Monday);
        ScheduleSlot survivor = Samples.Slot(room.Id, DayOfWeek.Tuesday);
        await Slots.AddAsync(doomed, None);
        await Slots.AddAsync(survivor, None);
        await Slots.DeleteAsync(doomed.Id, None);
        Assert.NotNull(await Slots.FindByIdAsync(survivor.Id, None));
    }

    [Fact]
    public async Task Delete_Slot_DoesNotDeleteItsRoom()
    {
        Room room = await SeedRoomAsync();
        ScheduleSlot slot = Samples.Slot(room.Id);
        await Slots.AddAsync(slot, None);
        await Slots.DeleteAsync(slot.Id, None);
        Assert.NotNull(await Rooms.FindByIdAsync(room.Id, None));
    }
}
