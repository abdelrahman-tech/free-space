using System.Xml;
using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Application.Rooms;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Rooms;

public sealed class RoomOptionsTests
{
    [Theory]
    [InlineData("https://freespace.college.edu", "https://freespace.college.edu")]
    [InlineData("  https://freespace.college.edu/  ", "https://freespace.college.edu")]
    [InlineData("http://localhost:5000", "http://localhost:5000")]
    [InlineData("https://college.edu/apps/free-space/", "https://college.edu/apps/free-space")]
    [InlineData("HTTPS://College.EDU", "https://college.edu")]
    public void Constructor_ValidBaseUrl_IsNormalised(string input, string expected) => Assert.Equal(expected, new RoomOptions(input).PublicBaseUrl);
}

public sealed class RoomOptionsRejectionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("college.edu")]
    [InlineData("/relative/path")]
    [InlineData("ftp://college.edu")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user:secret@college.edu")]
    [InlineData("https://college.edu/?a=b")]
    [InlineData("https://college.edu/#top")]
    public void Constructor_UnusableBaseUrl_FailsAtStartUp(string? input) => Assert.Equal("baseUrl", TestData.ValidationParameter(() => new RoomOptions(input!)));
}

public sealed class RoomServiceListTests
{
    private readonly TestWorld _world = new();
    private Actor Viewer => TestWorld.ActorFor(_world.AddInstructor("dr.viewer"));

    [Fact]
    public async Task ListRoomsAsync_OccupiedRoom_ShowsWhoHoldsItAndUntilWhen()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall(defaultMinutes: 90);
        await _world.CheckInAsync(phone, hall);
        RoomStatusView row = Assert.Single(await _world.RoomService.ListRoomsAsync(Viewer, CancellationToken.None));
        Assert.Equal(RoomStatus.Occupied, row.Status);
        Assert.Equal(phone.Owner.FullName, row.OccupiedByName);
        Assert.Equal(TestWorld.Start + TimeSpan.FromMinutes(90), row.ExpectedEndTime);
    }

    [Fact]
    public async Task ListRoomsAsync_AvailableRoom_HasNoOccupant()
    {
        _world.AddHall();
        RoomStatusView row = Assert.Single(await _world.RoomService.ListRoomsAsync(Viewer, CancellationToken.None));
        Assert.Null(row.OccupiedByName);
        Assert.Null(row.CheckInTime);
    }

    [Fact]
    public async Task ListRoomsAsync_IsSortedByBuildingThenFloorThenCodeIgnoringCase()
    {
        _world.AddHall("b-2", building: "Main Building", floor: 2);
        _world.AddHall("A-9", building: "engineering", floor: 3);
        _world.AddHall("A-1", building: "Main Building", floor: 1);
        _world.AddHall("a-2", building: "Main Building", floor: 2);
        IReadOnlyList<RoomStatusView> rows = await _world.RoomService.ListRoomsAsync(Viewer, CancellationToken.None);
        Assert.Equal(["A-9", "A-1", "a-2", "b-2"], rows.Select(row => row.Code).ToArray());
    }

    [Fact] public async Task ListRoomsAsync_NoRooms_ReturnsAnEmptyList() => Assert.Empty(await _world.RoomService.ListRoomsAsync(Viewer, CancellationToken.None));
    [Fact] public async Task ListRoomsAsync_WithoutViewRooms_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.ListRoomsAsync(TestWorld.ActorFor(_world.AddInstructor("dr.blind", true, PermissionCodes.CheckIn)), CancellationToken.None));

    [Fact]
    public async Task ListRoomsAsync_MixesHallsAndLabsWithTheirTypes()
    {
        _world.AddHall("H-1");
        _world.AddLab("L-1");
        IReadOnlyList<RoomStatusView> rows = await _world.RoomService.ListRoomsAsync(Viewer, CancellationToken.None);
        Assert.Equal([RoomType.LectureHall, RoomType.Lab], rows.OrderBy(row => row.Code).Select(row => row.RoomType).ToArray());
    }

    // ---- ListAvailableRoomsAsync ----
    [Fact]
    public async Task ListAvailableRoomsAsync_ExcludesOccupiedRooms()
    {
        Phone phone = _world.AddPhone();
        LectureHall taken = _world.AddHall("A-1");
        _world.AddHall("A-2");
        await _world.CheckInAsync(phone, taken);
        Assert.Equal("A-2", Assert.Single(await _world.RoomService.ListAvailableRoomsAsync(Viewer, CancellationToken.None)).Code);
    }

    [Fact]
    public async Task ListAvailableRoomsAsync_EveryRoomOccupied_ReturnsAnEmptyList()
    {
        Phone phone = _world.AddPhone();
        await _world.CheckInAsync(phone, _world.AddHall());
        Assert.Empty(await _world.RoomService.ListAvailableRoomsAsync(Viewer, CancellationToken.None));
    }

    [Fact]
    public async Task ListAvailableRoomsAsync_RoomReturnsAfterCheckOut()
    {
        Phone phone = _world.AddPhone();
        await _world.CheckInAsync(phone, _world.AddHall());
        await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);
        Assert.Single(await _world.RoomService.ListAvailableRoomsAsync(Viewer, CancellationToken.None));
    }

    [Fact] public async Task ListAvailableRoomsAsync_WithoutViewRooms_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.ListAvailableRoomsAsync(TestWorld.ActorFor(_world.AddInstructor("dr.blind", true, PermissionCodes.CheckIn)), CancellationToken.None));

    [Fact]
    public async Task ListAvailableRoomsAsync_KeepsTheBoardOrder()
    {
        _world.AddHall("B-1", building: "Main Building", floor: 1);
        _world.AddHall("A-1", building: "Annex", floor: 4);
        Assert.Equal(["A-1", "B-1"], (await _world.RoomService.ListAvailableRoomsAsync(Viewer, CancellationToken.None)).Select(row => row.Code).ToArray());
    }
}

public sealed class RoomServiceCreateTests
{
    private readonly TestWorld _world = new();

    private static RoomData Hall(string code = "A-101") => new(RoomType.LectureHall, code, "Main Building", 1, 120, 90, IsAmphitheater: true);

    [Fact]
    public async Task CreateRoomAsync_LectureHall_IsStoredAvailableWithAnActiveQrCodeAndAnnounced()
    {
        EventProbe probe = _world.ProbeEvents();
        Room created = await _world.RoomService.CreateRoomAsync(_world.AdminActor, Hall(), CancellationToken.None);
        Room stored = (await _world.Rooms.FindByIdAsync(created.Id, CancellationToken.None))!;
        Assert.Equal(RoomStatus.Available, stored.Status);
        Assert.True(((LectureHall)stored).IsAmphitheater);
        Assert.True(stored.QrCode!.IsActive);
        Assert.Equal(RoomStatus.Available, Assert.Single(await probe.StopAndReadAsync()).Status);
    }

    [Fact]
    public async Task CreateRoomAsync_Lab_KeepsItsLabType()
    {
        Room created = await _world.RoomService.CreateRoomAsync(_world.AdminActor, new RoomData(RoomType.Lab, "LAB-7", "Engineering", 2, 30, 60, LabType: "Networks"), CancellationToken.None);
        Assert.Equal("Networks", ((Lab)(await _world.Rooms.FindByIdAsync(created.Id, CancellationToken.None))!).LabType);
    }

    [Fact]
    public async Task CreateRoomAsync_QrPayloadPointsAtTheConfiguredScanPage()
    {
        Room created = await _world.RoomService.CreateRoomAsync(_world.AdminActor, Hall(), CancellationToken.None);
        Assert.Equal($"{TestWorld.BaseUrl}/scan.html?t={created.QrCode!.Token}", created.QrCode.Payload);
    }

    [Fact]
    public async Task CreateRoomAsync_EveryRoomGetsItsOwnToken()
    {
        Room first = await _world.RoomService.CreateRoomAsync(_world.AdminActor, Hall("A-1"), CancellationToken.None);
        Room second = await _world.RoomService.CreateRoomAsync(_world.AdminActor, Hall("A-2"), CancellationToken.None);
        Assert.NotEqual(first.QrCode!.Token, second.QrCode!.Token);
    }

    [Theory]
    [InlineData("A-101")]
    [InlineData("a-101")]
    [InlineData("  A-101  ")]
    public async Task CreateRoomAsync_DuplicateCodeIgnoringCaseAndPadding_Conflicts(string duplicate)
    {
        await _world.RoomService.CreateRoomAsync(_world.AdminActor, Hall("A-101"), CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() => _world.RoomService.CreateRoomAsync(_world.AdminActor, Hall(duplicate), CancellationToken.None));
    }

    [Fact] public async Task CreateRoomAsync_InstructorWithoutManageRooms_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.CreateRoomAsync(TestWorld.ActorFor(_world.AddInstructor()), Hall(), CancellationToken.None));
    [Fact] public async Task CreateRoomAsync_AdministratorWithoutManageRooms_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.CreateRoomAsync(TestWorld.ActorFor(_world.AddAdmin("admin.narrow", PermissionCodes.ViewRooms)), Hall(), CancellationToken.None));
    [Fact] public async Task CreateRoomAsync_NullData_Throws() => Assert.Equal("data", await TestData.ValidationParameterAsync(() => _world.RoomService.CreateRoomAsync(_world.AdminActor, null!, CancellationToken.None)));
}

public sealed class RoomServiceCreateValidationTests
{
    private readonly TestWorld _world = new();

    private async Task<string> RejectedParameterAsync(RoomData data)
    {
        string parameter = await TestData.ValidationParameterAsync(() => _world.RoomService.CreateRoomAsync(_world.AdminActor, data, CancellationToken.None));
        Assert.Empty(await _world.Rooms.ListAsync(CancellationToken.None));
        return parameter;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateRoomAsync_BlankCode_IsRejected(string? code) => Assert.Equal("code", await RejectedParameterAsync(new RoomData(RoomType.LectureHall, code!, "Main", 1, 10, 60)));

    [Fact] public async Task CreateRoomAsync_BlankBuilding_IsRejected() => Assert.Equal("building", await RejectedParameterAsync(new RoomData(RoomType.LectureHall, "A-1", " ", 1, 10, 60)));
    [Fact] public async Task CreateRoomAsync_UnknownRoomType_IsRejected() => Assert.Equal("RoomType", await RejectedParameterAsync(new RoomData((RoomType)99, "A-1", "Main", 1, 10, 60)));
    [Fact] public async Task CreateRoomAsync_CodeLongerThanThirtyTwoCharacters_IsRejected() => Assert.Equal("code", await RejectedParameterAsync(new RoomData(RoomType.Lab, new string('C', 33), "Main", 1, 10, 60)));
}

public sealed class RoomServiceCreateRangeTests
{
    private readonly TestWorld _world = new();

    private async Task<string> RejectedParameterAsync(RoomData data)
    {
        string parameter = await TestData.ValidationParameterAsync(() => _world.RoomService.CreateRoomAsync(_world.AdminActor, data, CancellationToken.None));
        Assert.Empty(await _world.Rooms.ListAsync(CancellationToken.None));
        return parameter;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(5001)]
    public async Task CreateRoomAsync_CapacityOutsideOneToFiveThousand_IsRejected(int capacity) => Assert.Equal("capacity", await RejectedParameterAsync(new RoomData(RoomType.LectureHall, "A-1", "Main", 1, capacity, 60)));

    [Theory]
    [InlineData(0)]
    [InlineData(481)]
    public async Task CreateRoomAsync_DefaultDurationOutsideOneToFourHundredEighty_IsRejected(int minutes) => Assert.Equal("defaultDurationMinutes", await RejectedParameterAsync(new RoomData(RoomType.LectureHall, "A-1", "Main", 1, 10, minutes)));

    [Theory]
    [InlineData(-6)]
    [InlineData(101)]
    public async Task CreateRoomAsync_FloorOutsideTheSupportedRange_IsRejected(int floor) => Assert.Equal("floor", await RejectedParameterAsync(new RoomData(RoomType.LectureHall, "A-1", "Main", floor, 10, 60)));

    [Theory]
    [InlineData(-5, 5000, 1)]
    [InlineData(100, 1, 480)]
    public async Task CreateRoomAsync_BoundaryValues_AreAccepted(int floor, int capacity, int minutes)
    {
        Room room = await _world.RoomService.CreateRoomAsync(_world.AdminActor, new RoomData(RoomType.LectureHall, "EDGE", "Main", floor, capacity, minutes), CancellationToken.None);
        Assert.Equal(capacity, room.Capacity);
    }
}

public sealed class RoomServiceUpdateTests
{
    private readonly TestWorld _world = new();

    private static RoomData HallData(string code = "A-101", int capacity = 120, bool amphitheater = false) => new(RoomType.LectureHall, code, "Main Building", 1, capacity, 90, amphitheater);

    [Fact]
    public async Task UpdateRoomAsync_ChangesTheDetailsAndTheHallFlagAndAnnouncesIt()
    {
        LectureHall hall = _world.AddHall("A-101");
        EventProbe probe = _world.ProbeEvents();
        Room updated = await _world.RoomService.UpdateRoomAsync(_world.AdminActor, hall.Id, HallData("A-102", 200, amphitheater: true), CancellationToken.None);
        LectureHall stored = (LectureHall)(await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!;
        Assert.Equal("A-102", stored.Code);
        Assert.Equal(200, stored.Capacity);
        Assert.True(stored.IsAmphitheater);
        Assert.Equal(updated.Id, Assert.Single(await probe.StopAndReadAsync()).RoomId);
    }

    [Fact]
    public async Task UpdateRoomAsync_Lab_ChangesTheLabType()
    {
        Lab lab = _world.AddLab();
        await _world.RoomService.UpdateRoomAsync(_world.AdminActor, lab.Id, new RoomData(RoomType.Lab, lab.Code, "Engineering", 2, 30, 60, LabType: "Robotics"), CancellationToken.None);
        Assert.Equal("Robotics", ((Lab)(await _world.Rooms.FindByIdAsync(lab.Id, CancellationToken.None))!).LabType);
    }

    [Fact]
    public async Task UpdateRoomAsync_ChangingTheRoomType_IsRejected()
    {
        LectureHall hall = _world.AddHall();
        Assert.Equal("RoomType", await TestData.ValidationParameterAsync(() => _world.RoomService.UpdateRoomAsync(_world.AdminActor, hall.Id, new RoomData(RoomType.Lab, hall.Code, "Main", 1, 10, 60), CancellationToken.None)));
    }

    [Fact]
    public async Task UpdateRoomAsync_CodeOfAnotherRoom_Conflicts()
    {
        _world.AddHall("A-101");
        LectureHall second = _world.AddHall("A-102");
        await Assert.ThrowsAsync<ConflictException>(() => _world.RoomService.UpdateRoomAsync(_world.AdminActor, second.Id, HallData("a-101"), CancellationToken.None));
    }

    [Fact]
    public async Task UpdateRoomAsync_KeepingItsOwnCodeUnderAnotherCase_IsAllowed()
    {
        LectureHall hall = _world.AddHall("A-101");
        await _world.RoomService.UpdateRoomAsync(_world.AdminActor, hall.Id, HallData("a-101"), CancellationToken.None);
        Assert.Equal("a-101", (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.Code);
    }

    [Fact] public async Task UpdateRoomAsync_UnknownRoom_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.UpdateRoomAsync(_world.AdminActor, Guid.CreateVersion7(), HallData(), CancellationToken.None));
    [Fact] public async Task UpdateRoomAsync_WithoutManageRooms_IsForbidden() { LectureHall hall = _world.AddHall(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.UpdateRoomAsync(TestWorld.ActorFor(_world.AddInstructor()), hall.Id, HallData(), CancellationToken.None)); }
    [Fact] public async Task UpdateRoomAsync_NullData_Throws() { LectureHall hall = _world.AddHall(); Assert.Equal("data", await TestData.ValidationParameterAsync(() => _world.RoomService.UpdateRoomAsync(_world.AdminActor, hall.Id, null!, CancellationToken.None))); }

    [Fact]
    public async Task UpdateRoomAsync_InvalidData_LeavesTheStoredRoomUntouched()
    {
        LectureHall hall = _world.AddHall("A-101");
        int updatesBefore = _world.Rooms.UpdateCount;
        await Assert.ThrowsAsync<DomainValidationException>(() => _world.RoomService.UpdateRoomAsync(_world.AdminActor, hall.Id, HallData("A-777", capacity: 0), CancellationToken.None));
        Room stored = (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!;
        Assert.Equal("A-101", stored.Code);
        Assert.Equal(updatesBefore, _world.Rooms.UpdateCount);
    }

    [Fact]
    public async Task UpdateRoomAsync_OccupiedRoom_CanBeEditedAndStaysOccupiedWithItsQrToken()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(phone, hall);
        await _world.RoomService.UpdateRoomAsync(_world.AdminActor, hall.Id, HallData("A-101", capacity: 150), CancellationToken.None);
        Room stored = (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!;
        Assert.Equal(RoomStatus.Occupied, stored.Status);
        Assert.Equal(hall.QrCode!.Token, stored.QrCode!.Token);
    }
}

public sealed class RoomServiceDeleteTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task DeleteRoomAsync_AvailableRoomWithoutHistory_IsRemovedAndAnnounced()
    {
        LectureHall hall = _world.AddHall();
        EventProbe probe = _world.ProbeEvents();
        await _world.RoomService.DeleteRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        Assert.Null(await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None));
        Assert.Single(await probe.StopAndReadAsync());
    }

    [Fact]
    public async Task DeleteRoomAsync_OccupiedRoom_Conflicts()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(phone, hall);
        await Assert.ThrowsAsync<ConflictException>(() => _world.RoomService.DeleteRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None));
        Assert.NotNull(await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None));
    }

    [Fact] public async Task DeleteRoomAsync_UnknownRoom_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.DeleteRoomAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task DeleteRoomAsync_RoomWithUsageHistory_Conflicts() { LectureHall hall = _world.AddHall(); _world.Rooms.MarkHasHistory(hall.Id); await Assert.ThrowsAsync<ConflictException>(() => _world.RoomService.DeleteRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None)); Assert.NotNull(await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None)); }
    [Fact] public async Task DeleteRoomAsync_WithoutManageRooms_IsForbidden() { LectureHall hall = _world.AddHall(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.DeleteRoomAsync(TestWorld.ActorFor(_world.AddInstructor()), hall.Id, CancellationToken.None)); }
    [Fact] public async Task DeleteRoomAsync_SecondDelete_ThrowsNotFound() { LectureHall hall = _world.AddHall(); await _world.RoomService.DeleteRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None); await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.DeleteRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None)); }

    [Fact]
    public async Task DeleteRoomAsync_FreesTheCodeForANewRoom()
    {
        LectureHall hall = _world.AddHall("A-101");
        await _world.RoomService.DeleteRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        Room again = await _world.RoomService.CreateRoomAsync(_world.AdminActor, new RoomData(RoomType.LectureHall, "A-101", "Main", 1, 10, 60), CancellationToken.None);
        Assert.NotEqual(hall.Id, again.Id);
    }

    [Fact]
    public async Task DeleteRoomAsync_TheOldQrTokenStopsWorkingForCheckIn()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        string token = hall.QrCode!.Token;
        await _world.RoomService.DeleteRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        (Guid challengeId, byte[] signature) = await _world.SignScanAsync(phone, token);
        await Assert.ThrowsAsync<NotFoundException>(() => _world.OccupancyService.CheckInAsync(phone.Actor, token, phone.Device.Id, challengeId, signature, CancellationToken.None));
    }
}

public sealed class RoomServiceRegenerateQrCodeTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task RegenerateQrCodeAsync_IssuesAFreshTokenAndPersistsIt()
    {
        LectureHall hall = _world.AddHall();
        QRCode fresh = await _world.RoomService.RegenerateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        Assert.NotEqual(hall.QrCode!.Token, fresh.Token);
        Assert.Equal(fresh.Token, (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.QrCode!.Token);
    }

    [Fact]
    public async Task RegenerateQrCodeAsync_ThePreviouslyPrintedCodeStopsWorkingImmediately()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        string oldToken = hall.QrCode!.Token;
        await _world.RoomService.RegenerateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        (Guid challengeId, byte[] signature) = await _world.SignScanAsync(phone, oldToken);
        await Assert.ThrowsAsync<NotFoundException>(() => _world.OccupancyService.CheckInAsync(phone.Actor, oldToken, phone.Device.Id, challengeId, signature, CancellationToken.None));
    }

    [Fact]
    public async Task RegenerateQrCodeAsync_ReactivatesADeactivatedCode()
    {
        LectureHall hall = _world.AddHall(qrActive: false);
        Assert.True((await _world.RoomService.RegenerateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None)).IsActive);
    }

    [Fact]
    public async Task RegenerateQrCodeAsync_RoomWithoutAnyQrCode_GetsOne()
    {
        Guid id = Guid.CreateVersion7();
        _world.Rooms.Seed(new LectureHall(id, "BARE", "Main", 1, 10, RoomStatus.Available, 60, 0, false));
        QRCode created = await _world.RoomService.RegenerateQrCodeAsync(_world.AdminActor, id, CancellationToken.None);
        Assert.True(created.Payload.StartsWith(TestWorld.BaseUrl, StringComparison.Ordinal));
    }

    [Fact] public async Task RegenerateQrCodeAsync_UnknownRoom_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.RegenerateQrCodeAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task RegenerateQrCodeAsync_WithoutManageRooms_IsForbidden() { LectureHall hall = _world.AddHall(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.RegenerateQrCodeAsync(TestWorld.ActorFor(_world.AddInstructor()), hall.Id, CancellationToken.None)); }

    [Fact]
    public async Task RegenerateQrCodeAsync_WhileTheRoomIsOccupied_DoesNotDisturbTheSession()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(phone, hall);
        await _world.RoomService.RegenerateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        Assert.Equal(RoomStatus.Occupied, (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.Status);
        Assert.NotNull(await _world.Occupancy.FindActiveByInstructorAsync(phone.Owner.Id, CancellationToken.None));
    }
}

public sealed class RoomServiceDeactivateQrCodeTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task DeactivateQrCodeAsync_DisablesTheCodeButKeepsTheToken()
    {
        LectureHall hall = _world.AddHall();
        await _world.RoomService.DeactivateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        QRCode stored = (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.QrCode!;
        Assert.False(stored.IsActive);
        Assert.Equal(hall.QrCode!.Token, stored.Token);
    }

    [Fact]
    public async Task DeactivateQrCodeAsync_ScansOfTheDisabledCodeAreRejected()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        string token = hall.QrCode!.Token;
        await _world.RoomService.DeactivateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        (Guid challengeId, byte[] signature) = await _world.SignScanAsync(phone, token);
        await Assert.ThrowsAsync<NotFoundException>(() => _world.OccupancyService.CheckInAsync(phone.Actor, token, phone.Device.Id, challengeId, signature, CancellationToken.None));
    }

    [Fact] public async Task DeactivateQrCodeAsync_CalledTwice_IsIdempotent() { LectureHall hall = _world.AddHall(); await _world.RoomService.DeactivateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None); await _world.RoomService.DeactivateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None); Assert.False((await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.QrCode!.IsActive); }
    [Fact] public async Task DeactivateQrCodeAsync_UnknownRoom_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.DeactivateQrCodeAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task DeactivateQrCodeAsync_RoomWithoutAQrCode_ThrowsNotFound() { Guid id = Guid.CreateVersion7(); _world.Rooms.Seed(new LectureHall(id, "BARE", "Main", 1, 10, RoomStatus.Available, 60, 0, false)); await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.DeactivateQrCodeAsync(_world.AdminActor, id, CancellationToken.None)); }
    [Fact] public async Task DeactivateQrCodeAsync_WithoutManageRooms_IsForbidden() { LectureHall hall = _world.AddHall(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.DeactivateQrCodeAsync(TestWorld.ActorFor(_world.AddInstructor()), hall.Id, CancellationToken.None)); }
}

public sealed class RoomServiceGetQrImageTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task GetQrImageAsync_ActiveCode_IsAWellFormedSvgDocument()
    {
        LectureHall hall = _world.AddHall();
        string svg = await _world.RoomService.GetQrImageAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        XmlDocument document = new();
        document.LoadXml(svg);
        Assert.Equal("svg", document.DocumentElement!.LocalName);
    }

    [Fact] public async Task GetQrImageAsync_DeactivatedCode_Conflicts() { LectureHall hall = _world.AddHall(qrActive: false); await Assert.ThrowsAsync<ConflictException>(() => _world.RoomService.GetQrImageAsync(_world.AdminActor, hall.Id, CancellationToken.None)); }
    [Fact] public async Task GetQrImageAsync_RoomWithoutAQrCode_ThrowsNotFound() { Guid id = Guid.CreateVersion7(); _world.Rooms.Seed(new LectureHall(id, "BARE", "Main", 1, 10, RoomStatus.Available, 60, 0, false)); await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.GetQrImageAsync(_world.AdminActor, id, CancellationToken.None)); }
    [Fact] public async Task GetQrImageAsync_UnknownRoom_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.GetQrImageAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task GetQrImageAsync_WithoutManageRooms_IsForbidden() { LectureHall hall = _world.AddHall(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.GetQrImageAsync(TestWorld.ActorFor(_world.AddInstructor()), hall.Id, CancellationToken.None)); }

    [Fact]
    public async Task GetQrImageAsync_DifferentRooms_GetDifferentImages()
    {
        string first = await _world.RoomService.GetQrImageAsync(_world.AdminActor, _world.AddHall("A-1").Id, CancellationToken.None);
        string second = await _world.RoomService.GetQrImageAsync(_world.AdminActor, _world.AddHall("A-2").Id, CancellationToken.None);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task GetQrImageAsync_AfterRegeneration_TheImageChanges()
    {
        LectureHall hall = _world.AddHall();
        string before = await _world.RoomService.GetQrImageAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        await _world.RoomService.RegenerateQrCodeAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        Assert.NotEqual(before, await _world.RoomService.GetQrImageAsync(_world.AdminActor, hall.Id, CancellationToken.None));
    }
}

public sealed class RoomServiceGetTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task GetRoomAsync_ExistingRoom_ReturnsItWithItsQrCode()
    {
        LectureHall hall = _world.AddHall();
        Room found = await _world.RoomService.GetRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None);
        Assert.Equal(hall.Id, found.Id);
        Assert.Equal(hall.QrCode!.Token, found.QrCode!.Token);
    }

    [Fact]
    public async Task GetRoomAsync_Lab_ReturnsTheLabSubtype()
    {
        Lab lab = _world.AddLab();
        Assert.True(await _world.RoomService.GetRoomAsync(_world.AdminActor, lab.Id, CancellationToken.None) is Lab);
    }

    [Fact] public async Task GetRoomAsync_UnknownRoom_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.GetRoomAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task GetRoomAsync_EmptyGuid_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.RoomService.GetRoomAsync(_world.AdminActor, Guid.Empty, CancellationToken.None));

    [Fact]
    public async Task GetRoomAsync_InstructorWithoutManageRooms_IsForbiddenBecauseTheQrTokenIsASecret()
    {
        LectureHall hall = _world.AddHall();
        await Assert.ThrowsAsync<ForbiddenException>(() => _world.RoomService.GetRoomAsync(TestWorld.ActorFor(_world.AddInstructor()), hall.Id, CancellationToken.None));
    }

    [Fact]
    public async Task GetRoomAsync_OccupiedRoom_ReportsItAsOccupied()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(phone, hall);
        Assert.Equal(RoomStatus.Occupied, (await _world.RoomService.GetRoomAsync(_world.AdminActor, hall.Id, CancellationToken.None)).Status);
    }
}
