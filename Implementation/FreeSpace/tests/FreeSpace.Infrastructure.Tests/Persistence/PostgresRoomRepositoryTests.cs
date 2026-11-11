using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public sealed class PostgresRoomRepositoryAddTests : DatabaseTestBase
{
    [Fact]
    public async Task Add_LectureHall_RoundTripsEveryField()
    {
        LectureHall original = Samples.Hall(code: "H 101", building: "Science", floor: -1, capacity: 350, amphitheater: true, defaultMinutes: 120);
        await Rooms.AddAsync(original, None);
        LectureHall loaded = (LectureHall)(await Rooms.FindByIdAsync(original.Id, None))!;
        Assert.Equal("H 101", loaded.Code);
        Assert.Equal("Science", loaded.Building);
        Assert.Equal(-1, loaded.Floor);
        Assert.Equal(350, loaded.Capacity);
        Assert.True(loaded.IsAmphitheater);
        Assert.Equal(120, loaded.DefaultDurationMinutes);
        Assert.Equal(RoomStatus.Available, loaded.Status);
        Assert.Equal(0L, loaded.Version);
    }

    [Fact]
    public async Task Add_Lab_RoundTripsItsLabType()
    {
        Lab original = Samples.Lab(labType: "Networking");
        await Rooms.AddAsync(original, None);
        Lab loaded = (Lab)(await Rooms.FindByIdAsync(original.Id, None))!;
        Assert.Equal("Networking", loaded.LabType);
        Assert.Equal(RoomType.Lab, loaded.RoomType);
    }

    [Fact]
    public async Task Add_LabWithoutType_StoresNull()
    {
        Lab original = Samples.Lab(labType: null);
        await Rooms.AddAsync(original, None);
        Assert.Null(((Lab)(await Rooms.FindByIdAsync(original.Id, None))!).LabType);
    }

    [Fact]
    public async Task Add_RoomWithQrCode_PersistsTheCode()
    {
        LectureHall hall = Samples.Hall();
        hall.AttachQrCode(Samples.Qr(hall.Id, "token-for-add-0001"));
        await Rooms.AddAsync(hall, None);
        QRCode qr = (await Rooms.FindByIdAsync(hall.Id, None))!.QrCode!;
        Assert.Equal("token-for-add-0001", qr.Token);
        Assert.Equal(hall.QrCode!.Payload, qr.Payload);
        Assert.True(qr.IsActive);
    }

    [Fact]
    public async Task Add_RoomWithoutQrCode_HasNone() => Assert.Null((await Rooms.FindByIdAsync((await SeedRoomAsync()).Id, None))!.QrCode);

    [Fact]
    public async Task Add_CodeDifferingOnlyInCase_IsAConflict()
    {
        await Rooms.AddAsync(Samples.Hall(code: "H101"), None);
        ConflictException error = await Assert.ThrowsAsync<ConflictException>(() => Rooms.AddAsync(Samples.Lab(code: "h101"), None));
        Assert.Contains("h101", error.Message);
    }

    [Fact]
    public async Task Add_DuplicateCode_LeavesNoOrphanSubtypeRow()
    {
        await Rooms.AddAsync(Samples.Hall(code: "DUP1"), None);
        Lab rejected = Samples.Lab(code: "DUP1");
        await Assert.ThrowsAsync<ConflictException>(() => Rooms.AddAsync(rejected, None));
        Assert.Null(await Rooms.FindByIdAsync(rejected.Id, None));
        Assert.Equal(1, (await Rooms.ListAsync(None)).Count);
    }

    [Fact]
    public async Task Add_SameQrTokenForTwoRooms_IsAConflictAndRollsTheSecondRoomBack()
    {
        LectureHall first = Samples.Hall();
        first.AttachQrCode(Samples.Qr(first.Id, "shared-token-value-1"));
        await Rooms.AddAsync(first, None);
        Lab second = Samples.Lab();
        second.AttachQrCode(Samples.Qr(second.Id, "shared-token-value-1"));
        await Assert.ThrowsAsync<ConflictException>(() => Rooms.AddAsync(second, None));
        Assert.Null(await Rooms.FindByIdAsync(second.Id, None));
    }

    [Fact] public async Task Add_Null_Throws() => await Assert.ThrowsAsync<ArgumentNullException>(() => Rooms.AddAsync(null!, None));
}

public sealed class PostgresRoomRepositoryFindTests : DatabaseTestBase
{
    [Fact]
    public async Task FindById_UnknownRoom_ReturnsNull() => Assert.Null(await Rooms.FindByIdAsync(Guid.CreateVersion7(), None));

    [Fact]
    public async Task FindById_ReturnsTheRightSubtype()
    {
        Room hall = await SeedRoomAsync(Samples.Hall());
        Room lab = await SeedRoomAsync(Samples.Lab());
        Assert.True(await Rooms.FindByIdAsync(hall.Id, None) is LectureHall);
        Assert.True(await Rooms.FindByIdAsync(lab.Id, None) is Lab);
    }

    [Fact]
    public async Task FindById_OccupiedRoom_CarriesItsCurrentSession()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 60);
        await Occupancy.OpenAsync(session, None);
        Room loaded = (await Rooms.FindByIdAsync(room.Id, None))!;
        Assert.Equal(RoomStatus.Occupied, loaded.Status);
        Assert.Equal(session.Id, loaded.GetCurrentSession()!.Id);
        Assert.Equal(1L, loaded.Version);
    }

    [Fact]
    public async Task FindById_AfterCheckOut_IsAvailableWithoutASession()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 60);
        await Occupancy.OpenAsync(session, None);
        session.Close(CheckOutType.Manual, Samples.Now.AddMinutes(10));
        await Occupancy.CloseAsync(session, None);
        Room loaded = (await Rooms.FindByIdAsync(room.Id, None))!;
        Assert.Equal(RoomStatus.Available, loaded.Status);
        Assert.Null(loaded.GetCurrentSession());
        Assert.Equal(2L, loaded.Version);
    }

    [Fact]
    public async Task FindById_AfterTheRoomWasDeleted_ReturnsNull()
    {
        Room room = await SeedRoomAsync();
        await Rooms.DeleteAsync(room.Id, None);
        Assert.Null(await Rooms.FindByIdAsync(room.Id, None));
    }

    [Fact]
    public async Task FindByCode_ExactAndCaseInsensitive_BothMatch()
    {
        Room room = await SeedRoomAsync(Samples.Hall(code: "Hall-7"));
        Assert.Equal(room.Id, (await Rooms.FindByCodeAsync("Hall-7", None))!.Id);
        Assert.Equal(room.Id, (await Rooms.FindByCodeAsync("hALL-7", None))!.Id);
    }

    [Fact]
    public async Task FindByCode_SurroundingWhitespace_IsTrimmed()
    {
        Room room = await SeedRoomAsync(Samples.Hall(code: "TRIM1"));
        Assert.Equal(room.Id, (await Rooms.FindByCodeAsync("  TRIM1  ", None))!.Id);
    }

    [Fact] public async Task FindByCode_Unknown_ReturnsNull() => Assert.Null(await Rooms.FindByCodeAsync("ZZZ", None));
    [Fact] public async Task FindByCode_Empty_ReturnsNull() => Assert.Null(await Rooms.FindByCodeAsync(string.Empty, None));
    [Fact] public async Task FindByCode_InjectionAttempt_ReturnsNull() { await SeedRoomAsync(); Assert.Null(await Rooms.FindByCodeAsync("' OR 1=1 --", None)); }
    [Fact] public async Task FindByCode_PartialMatch_DoesNotMatch() { await SeedRoomAsync(Samples.Hall(code: "H1010")); Assert.Null(await Rooms.FindByCodeAsync("H101", None)); }

    [Fact]
    public async Task FindByQrToken_ExistingToken_FindsTheRoom()
    {
        LectureHall hall = Samples.Hall();
        hall.AttachQrCode(Samples.Qr(hall.Id, "find-me-token-00001"));
        await Rooms.AddAsync(hall, None);
        Assert.Equal(hall.Id, (await Rooms.FindByQrTokenAsync("find-me-token-00001", None))!.Id);
    }

    [Fact] public async Task FindByQrToken_Unknown_ReturnsNull() => Assert.Null(await Rooms.FindByQrTokenAsync("nope", None));
    [Fact] public async Task FindByQrToken_Empty_ReturnsNull() => Assert.Null(await Rooms.FindByQrTokenAsync(string.Empty, None));

    [Fact]
    public async Task FindByQrToken_IsCaseSensitive()
    {
        LectureHall hall = Samples.Hall();
        hall.AttachQrCode(Samples.Qr(hall.Id, "CaseSensitiveToken"));
        await Rooms.AddAsync(hall, None);
        Assert.Null(await Rooms.FindByQrTokenAsync("casesensitivetoken", None));
    }

    [Fact]
    public async Task FindByQrToken_RoomWithoutCode_IsNotMatchedByAnything()
    {
        await SeedRoomAsync();
        Assert.Null(await Rooms.FindByQrTokenAsync("anything", None));
    }

    [Fact]
    public async Task FindByQrToken_ReturnsTheOccupancyStateToo()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        LectureHall hall = Samples.Hall();
        hall.AttachQrCode(Samples.Qr(hall.Id, "occupied-token-0001"));
        await Rooms.AddAsync(hall, None);
        await Occupancy.OpenAsync(OccupancySession.Start(hall.Id, instructor.Id, device.Id, Samples.Now, 30), None);
        Assert.Equal(RoomStatus.Occupied, (await Rooms.FindByQrTokenAsync("occupied-token-0001", None))!.Status);
    }
}

public sealed class PostgresRoomRepositoryListTests : DatabaseTestBase
{
    [Fact] public async Task List_EmptyDatabase_ReturnsNothing() => Assert.Empty(await Rooms.ListAsync(None));

    [Fact]
    public async Task List_ReturnsEveryRoomOfBothTypes()
    {
        await SeedRoomAsync(Samples.Hall());
        await SeedRoomAsync(Samples.Lab());
        IReadOnlyList<Room> rooms = await Rooms.ListAsync(None);
        Assert.Equal(2, rooms.Count);
        Assert.True(rooms.Any(room => room is LectureHall) && rooms.Any(room => room is Lab));
    }

    [Fact]
    public async Task List_IsOrderedByBuildingFloorThenCode()
    {
        await SeedRoomAsync(Samples.Hall(code: "B2", building: "North", floor: 2));
        await SeedRoomAsync(Samples.Hall(code: "A1", building: "South", floor: 1));
        await SeedRoomAsync(Samples.Hall(code: "b1", building: "North", floor: 1));
        await SeedRoomAsync(Samples.Hall(code: "A2", building: "North", floor: 1));
        Assert.Equal(new[] { "A2", "b1", "B2", "A1" }, (await Rooms.ListAsync(None)).Select(room => room.Code).ToArray());
    }

    [Fact]
    public async Task List_IncludesQrCodesWhereTheyExist()
    {
        LectureHall withQr = Samples.Hall(code: "Q1");
        withQr.AttachQrCode(Samples.Qr(withQr.Id));
        await Rooms.AddAsync(withQr, None);
        await SeedRoomAsync(Samples.Hall(code: "Q2"));
        IReadOnlyList<Room> rooms = await Rooms.ListAsync(None);
        Assert.NotNull(rooms.Single(room => room.Code == "Q1").QrCode);
        Assert.Null(rooms.Single(room => room.Code == "Q2").QrCode);
    }

    [Fact]
    public async Task List_ShowsWhichRoomsAreOccupied()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room taken = await SeedRoomAsync(Samples.Hall(code: "TAKEN"));
        await SeedRoomAsync(Samples.Hall(code: "FREE"));
        await Occupancy.OpenAsync(OccupancySession.Start(taken.Id, instructor.Id, device.Id, Samples.Now, 60), None);
        IReadOnlyList<Room> rooms = await Rooms.ListAsync(None);
        Assert.Equal(RoomStatus.Occupied, rooms.Single(room => room.Code == "TAKEN").Status);
        Assert.Equal(RoomStatus.Available, rooms.Single(room => room.Code == "FREE").Status);
    }

    [Fact]
    public async Task List_ReturnsAFreshSnapshotEachTime()
    {
        await SeedRoomAsync();
        IReadOnlyList<Room> first = await Rooms.ListAsync(None);
        await SeedRoomAsync();
        Assert.Equal(1, first.Count);
        Assert.Equal(2, (await Rooms.ListAsync(None)).Count);
    }
}

public sealed class PostgresRoomRepositoryUpdateTests : DatabaseTestBase
{
    [Fact]
    public async Task Update_Details_ArePersisted()
    {
        LectureHall hall = Samples.Hall(code: "UPD1");
        await Rooms.AddAsync(hall, None);
        hall.UpdateDetails("UPD2", "Annex", 3, 90, 45);
        await Rooms.UpdateAsync(hall, None);
        Room loaded = (await Rooms.FindByIdAsync(hall.Id, None))!;
        Assert.Equal("UPD2", loaded.Code);
        Assert.Equal("Annex", loaded.Building);
        Assert.Equal(3, loaded.Floor);
        Assert.Equal(90, loaded.Capacity);
        Assert.Equal(45, loaded.DefaultDurationMinutes);
    }

    [Fact]
    public async Task Update_AmphitheaterFlag_IsPersisted()
    {
        LectureHall hall = Samples.Hall(amphitheater: false);
        await Rooms.AddAsync(hall, None);
        hall.SetAmphitheater(true);
        await Rooms.UpdateAsync(hall, None);
        Assert.True(((LectureHall)(await Rooms.FindByIdAsync(hall.Id, None))!).IsAmphitheater);
    }

    [Fact]
    public async Task Update_LabType_IsPersistedAndCanBeCleared()
    {
        Lab lab = Samples.Lab(labType: "Chemistry");
        await Rooms.AddAsync(lab, None);
        lab.SetLabType("Physics");
        await Rooms.UpdateAsync(lab, None);
        Assert.Equal("Physics", ((Lab)(await Rooms.FindByIdAsync(lab.Id, None))!).LabType);
        lab.SetLabType(null);
        await Rooms.UpdateAsync(lab, None);
        Assert.Null(((Lab)(await Rooms.FindByIdAsync(lab.Id, None))!).LabType);
    }

    [Fact]
    public async Task Update_Regenerated_QrCode_ReplacesTheOldToken()
    {
        LectureHall hall = Samples.Hall();
        hall.AttachQrCode(Samples.Qr(hall.Id, "old-token-00000001"));
        await Rooms.AddAsync(hall, None);
        hall.QrCode!.Regenerate("https://freespace.example", Samples.Now.AddDays(1));
        await Rooms.UpdateAsync(hall, None);
        Assert.Null(await Rooms.FindByQrTokenAsync("old-token-00000001", None));
        Assert.Equal(hall.Id, (await Rooms.FindByQrTokenAsync(hall.QrCode.Token, None))!.Id);
    }

    [Fact]
    public async Task Update_AddingAQrCodeToAnExistingRoom_InsertsIt()
    {
        LectureHall hall = Samples.Hall();
        await Rooms.AddAsync(hall, None);
        hall.AttachQrCode(Samples.Qr(hall.Id, "late-token-0000001"));
        await Rooms.UpdateAsync(hall, None);
        Assert.Equal("late-token-0000001", (await Rooms.FindByIdAsync(hall.Id, None))!.QrCode!.Token);
    }

    [Fact]
    public async Task Update_DoesNotOverwriteStatusOrVersionMaintainedByTheTrigger()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room stale = await SeedRoomAsync();                                    // loaded while still available, version 0
        await Occupancy.OpenAsync(OccupancySession.Start(stale.Id, instructor.Id, device.Id, Samples.Now, 60), None);
        stale.UpdateDetails(stale.Code, "Renamed building", stale.Floor, stale.Capacity, stale.DefaultDurationMinutes);
        await Rooms.UpdateAsync(stale, None);
        Room loaded = (await Rooms.FindByIdAsync(stale.Id, None))!;
        Assert.Equal(RoomStatus.Occupied, loaded.Status);
        Assert.Equal(1L, loaded.Version);
        Assert.Equal("Renamed building", loaded.Building);
    }

    [Fact]
    public async Task Update_CodeOfAnotherRoomDifferingInCase_IsAConflictAndChangesNothing()
    {
        await Rooms.AddAsync(Samples.Hall(code: "TAKEN"), None);
        LectureHall other = Samples.Hall(code: "OTHER", building: "Original");
        await Rooms.AddAsync(other, None);
        other.UpdateDetails("taken", "Changed", other.Floor, other.Capacity, other.DefaultDurationMinutes);
        await Assert.ThrowsAsync<ConflictException>(() => Rooms.UpdateAsync(other, None));
        Room loaded = (await Rooms.FindByIdAsync(other.Id, None))!;
        Assert.Equal("OTHER", loaded.Code);
        Assert.Equal("Original", loaded.Building);
    }

    [Fact]
    public async Task Update_KeepingTheOwnCode_IsNotAConflict()
    {
        LectureHall hall = Samples.Hall(code: "SELF");
        await Rooms.AddAsync(hall, None);
        hall.UpdateDetails("self", "Same", hall.Floor, hall.Capacity, hall.DefaultDurationMinutes);
        await Rooms.UpdateAsync(hall, None);
        Assert.Equal("self", (await Rooms.FindByIdAsync(hall.Id, None))!.Code);
    }

    [Fact] public async Task Update_UnknownRoom_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => Rooms.UpdateAsync(Samples.Hall(), None));
}

public sealed class PostgresRoomRepositoryDeleteTests : DatabaseTestBase
{
    [Fact]
    public async Task Delete_ExistingRoom_RemovesItWithItsSubtypeAndQrCode()
    {
        LectureHall hall = Samples.Hall();
        hall.AttachQrCode(Samples.Qr(hall.Id, "gone-token-0000001"));
        await Rooms.AddAsync(hall, None);
        Assert.True(await Rooms.DeleteAsync(hall.Id, None));
        Assert.Null(await Rooms.FindByIdAsync(hall.Id, None));
        Assert.Null(await Rooms.FindByQrTokenAsync("gone-token-0000001", None));
        await using PgSession session = await Source.OpenSessionAsync();
        Assert.Equal(0L, (await session.QueryAsync("SELECT (SELECT count(*) FROM lecture_halls) + (SELECT count(*) FROM qr_codes) AS n")).Rows[0].GetInt64("n"));
    }

    [Fact] public async Task Delete_UnknownRoom_ReturnsFalse() => Assert.False(await Rooms.DeleteAsync(Guid.CreateVersion7(), None));

    [Fact]
    public async Task Delete_RoomWithATimetable_RemovesTheTimetableToo()
    {
        Room room = await SeedRoomAsync();
        await Slots.AddAsync(Samples.Slot(room.Id), None);
        await Slots.AddAsync(Samples.Slot(room.Id, DayOfWeek.Tuesday), None);
        Assert.True(await Rooms.DeleteAsync(room.Id, None));
        Assert.Empty(await Slots.ListAsync(null, None));
    }

    [Fact]
    public async Task Delete_RoomWithUsageHistory_IsAConflictAndKeepsEverything()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await Slots.AddAsync(Samples.Slot(room.Id), None);
        OccupancySession session = OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 60);
        await Occupancy.OpenAsync(session, None);
        session.Close(CheckOutType.Manual, Samples.Now.AddMinutes(5));
        await Occupancy.CloseAsync(session, None);
        await Assert.ThrowsAsync<ConflictException>(() => Rooms.DeleteAsync(room.Id, None));
        Assert.NotNull(await Rooms.FindByIdAsync(room.Id, None));
        Assert.Equal(1, (await Slots.ListAsync(room.Id, None)).Count);   // the transaction rolled the timetable deletion back
    }

    [Fact]
    public async Task Delete_OccupiedRoom_IsAConflict()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await Occupancy.OpenAsync(OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 60), None);
        await Assert.ThrowsAsync<ConflictException>(() => Rooms.DeleteAsync(room.Id, None));
    }

    [Fact]
    public async Task Delete_RoomReferencedByAReport_IsAConflict()
    {
        Room room = await SeedRoomAsync();
        await Reports.AddAsync(new UsageReport(Guid.CreateVersion7(), new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), Samples.Now,
            [new UsageReportEntry(room.Id, new DateOnly(2026, 10, 5), 90, 60)]), None);
        await Assert.ThrowsAsync<ConflictException>(() => Rooms.DeleteAsync(room.Id, None));
    }

    [Fact]
    public async Task Delete_OneRoom_LeavesTheOthersAlone()
    {
        Room doomed = await SeedRoomAsync();
        Room survivor = await SeedRoomAsync();
        await Rooms.DeleteAsync(doomed.Id, None);
        Assert.NotNull(await Rooms.FindByIdAsync(survivor.Id, None));
    }

    [Fact]
    public async Task Delete_SecondCall_ReturnsFalse()
    {
        Room room = await SeedRoomAsync();
        await Rooms.DeleteAsync(room.Id, None);
        Assert.False(await Rooms.DeleteAsync(room.Id, None));
    }
}
