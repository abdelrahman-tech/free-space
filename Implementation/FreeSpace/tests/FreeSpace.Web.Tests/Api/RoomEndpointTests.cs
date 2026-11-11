using System.Xml.Linq;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class RoomListTests : ServerTestBase
{
    [Fact]
    public async Task List_EmptySystem_ReturnsAnEmptyArray()
    {
        ApiResponse response = await (await AdminAsync()).GetAsync("/api/rooms");
        Assert.Equal(200, response.Code);
        Assert.Equal(0, response.Json.GetArrayLength());
    }

    [Fact]
    public async Task List_IsSortedByBuildingFloorAndCode_ForAnInstructorToo()
    {
        ApiClient admin = await AdminAsync();
        await admin.PostAsync("/api/rooms", new RoomRequest(RoomType.LectureHall, "B2", "North", 2, 50, 60));
        await admin.PostAsync("/api/rooms", new RoomRequest(RoomType.Lab, "a1", "South", 1, 30, 90));
        await admin.PostAsync("/api/rooms", new RoomRequest(RoomType.LectureHall, "C1", "North", 1, 80, 60));
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        ApiResponse response = await instructor.GetAsync("/api/rooms");
        Assert.Equal(new[] { "C1", "B2", "a1" }, response.As<RoomStatusDto[]>().Select(room => room.Code).ToArray());
    }

    [Fact]
    public async Task List_NeverLeaksQrTokens()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        string body = (await instructor.GetAsync("/api/rooms")).Body;
        Assert.False(body.Contains(room.QrCode!.Token) || body.Contains("payload", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task List_WithoutASession_Returns401() => Assert.Equal(401, (await Anonymous().GetAsync("/api/rooms")).Code);

    [Fact]
    public async Task List_WithoutViewRoomsPermission_Returns403()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient blind, _) = await NewInstructorSessionAsync(admin, [PermissionCodes.CheckIn]);
        Assert.Equal(403, (await blind.GetAsync("/api/rooms")).Code);
    }

    [Fact]
    public async Task List_OccupiedRoomShowsTheOccupantAndTheTimes()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 45);
        TestPhone phone = await ReadyPhoneAsync(admin);
        Assert.Equal(200, (await phone.CheckInAsync(room.QrCode!.Token)).Code);
        RoomStatusDto listed = (await phone.Client.GetAsync("/api/rooms")).As<RoomStatusDto[]>().Single();
        Assert.Equal(RoomStatus.Occupied, listed.Status);
        Assert.Equal("Dr. Test Instructor", listed.OccupiedByName);
        Assert.Equal(InstructorTitle.Doctor, listed.OccupiedByTitle);
        Assert.Equal(TimeSpan.FromMinutes(45), listed.OccupiedUntil - listed.OccupiedSince);
    }

    [Fact]
    public async Task List_AvailableEndpointOmitsOccupiedRooms()
    {
        ApiClient admin = await AdminAsync();
        RoomDto taken = await Scenario.CreateRoomAsync(admin, "TAKEN");
        await Scenario.CreateRoomAsync(admin, "FREE");
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(taken.QrCode!.Token);
        Assert.Equal(new[] { "FREE" }, (await phone.Client.GetAsync("/api/rooms/available")).As<RoomStatusDto[]>().Select(room => room.Code).ToArray());
    }

    [Fact]
    public async Task List_EnumsAreCamelCaseStrings()
    {
        ApiClient admin = await AdminAsync();
        await Scenario.CreateRoomAsync(admin, type: RoomType.Lab);
        string body = (await admin.GetAsync("/api/rooms")).Body;
        Assert.Contains("\"roomType\":\"lab\"", body);
        Assert.Contains("\"status\":\"available\"", body);
    }
}

public sealed class RoomCreateTests : ServerTestBase
{
    [Fact]
    public async Task Create_LectureHall_Returns201WithLocationAndAPrintableQrPayload()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/rooms", new RoomRequest(RoomType.LectureHall, "H-201", "Science", 2, 120, 90, IsAmphitheater: true));
        Assert.Equal(201, response.Code);
        RoomDto room = response.As<RoomDto>();
        Assert.Equal($"/api/rooms/{room.Id}", response.Header("Location"));
        Assert.Equal(true, room.IsAmphitheater);
        Assert.True(room.QrCode!.IsActive);
        Assert.True(room.QrCode.Payload.StartsWith(TestServer.PublicBaseUrl + "/scan.html?t=" + room.QrCode.Token, StringComparison.Ordinal));
        Assert.InRange(room.QrCode.Token.Length, 16, 64);
    }

    [Fact]
    public async Task Create_Lab_KeepsItsLabType()
    {
        ApiClient admin = await AdminAsync();
        RoomDto lab = (await admin.PostAsync("/api/rooms", new RoomRequest(RoomType.Lab, "L-7", "Eng", 0, 24, 120, LabType: "Robotics"))).As<RoomDto>();
        Assert.Equal("Robotics", lab.LabType);
        Assert.Null(lab.IsAmphitheater);
    }

    [Fact]
    public async Task Create_CodeDifferingOnlyInCase_Returns409()
    {
        ApiClient admin = await AdminAsync();
        await Scenario.CreateRoomAsync(admin, "Dup-1");
        ApiResponse response = await admin.PostAsync("/api/rooms", new RoomRequest(RoomType.Lab, "dup-1", "Main", 1, 20, 60));
        Assert.Equal(409, response.Code);
        Assert.Contains("already exists", response.ProblemDetail);
    }

    [Theory]
    [InlineData(0, "capacity")]
    [InlineData(5001, "capacity")]
    public async Task Create_CapacityOutsideTheLimits_Returns400NamingTheField(int capacity, string field)
    {
        ApiResponse response = await (await AdminAsync()).PostAsync("/api/rooms", new RoomRequest(RoomType.LectureHall, "CAP", "Main", 1, capacity, 60));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty(field, out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(481)]
    public async Task Create_DefaultDurationOutsideOneMinuteToEightHours_Returns400(int minutes)
        => Assert.Equal(400, (await (await AdminAsync()).PostAsync("/api/rooms", new RoomRequest(RoomType.LectureHall, "DUR", "Main", 1, 10, minutes))).Code);

    [Fact]
    public async Task Create_MissingCode_Returns400()
        => Assert.Equal(400, (await (await AdminAsync()).PostRawAsync("/api/rooms", "{\"roomType\":\"lab\",\"building\":\"B\",\"floor\":1,\"capacity\":10,\"defaultDurationMinutes\":60}")).Code);

    [Fact]
    public async Task Create_AsAnInstructor_Returns403()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.PostAsync("/api/rooms", new RoomRequest(RoomType.Lab, "NOPE", "Main", 1, 10, 60))).Code);
    }

    [Fact]
    public async Task Create_WithoutASession_Returns401()
        => Assert.Equal(401, (await Anonymous().PostAsync("/api/rooms", new RoomRequest(RoomType.Lab, "NOPE", "Main", 1, 10, 60))).Code);
}

public sealed class RoomGetTests : ServerTestBase
{
    [Fact]
    public async Task Get_ReturnsTheRoomWithItsQrCode()
    {
        ApiClient admin = await AdminAsync();
        RoomDto created = await Scenario.CreateRoomAsync(admin);
        RoomDto fetched = (await admin.GetAsync($"/api/rooms/{created.Id}")).As<RoomDto>();
        Assert.Equal(created.QrCode!.Token, fetched.QrCode!.Token);
    }

    [Fact]
    public async Task Get_UnknownRoom_Returns404() => Assert.Equal(404, (await (await AdminAsync()).GetAsync($"/api/rooms/{Guid.CreateVersion7()}")).Code);

    [Fact]
    public async Task Get_AsAnInstructor_Returns403BecauseTheQrTokenIsASecret()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.GetAsync($"/api/rooms/{room.Id}")).Code);
    }

    [Fact]
    public async Task Get_WithoutASession_Returns401() => Assert.Equal(401, (await Anonymous().GetAsync($"/api/rooms/{Guid.CreateVersion7()}")).Code);

    [Fact]
    public async Task Get_Lab_ExposesTheLabTypeNotTheAmphitheaterFlag()
    {
        ApiClient admin = await AdminAsync();
        RoomDto lab = await Scenario.CreateRoomAsync(admin, type: RoomType.Lab);
        RoomDto fetched = (await admin.GetAsync($"/api/rooms/{lab.Id}")).As<RoomDto>();
        Assert.Equal("Networking", fetched.LabType);
        Assert.Null(fetched.IsAmphitheater);
    }
}

public sealed class RoomUpdateTests : ServerTestBase
{
    [Fact]
    public async Task Update_ChangesTheDetails()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "OLD-1");
        ApiResponse response = await admin.PutAsync($"/api/rooms/{room.Id}", new RoomRequest(RoomType.LectureHall, "NEW-1", "Annex", 3, 200, 75, IsAmphitheater: true));
        Assert.Equal(200, response.Code);
        RoomDto updated = response.As<RoomDto>();
        Assert.Equal("NEW-1", updated.Code);
        Assert.Equal("Annex", updated.Building);
        Assert.Equal(75, updated.DefaultDurationMinutes);
        Assert.Equal(true, updated.IsAmphitheater);
    }

    [Fact]
    public async Task Update_KeepsTheQrCodeUntouched()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        RoomDto updated = (await admin.PutAsync($"/api/rooms/{room.Id}", new RoomRequest(RoomType.LectureHall, room.Code, "Moved", 1, 60, 60))).As<RoomDto>();
        Assert.Equal(room.QrCode!.Token, updated.QrCode!.Token);
    }

    [Fact]
    public async Task Update_ChangingTheRoomType_Returns400()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        Assert.Equal(400, (await admin.PutAsync($"/api/rooms/{room.Id}", new RoomRequest(RoomType.Lab, room.Code, "Main", 1, 60, 60))).Code);
    }

    [Fact]
    public async Task Update_CodeOfAnotherRoom_Returns409()
    {
        ApiClient admin = await AdminAsync();
        await Scenario.CreateRoomAsync(admin, "TAKEN");
        RoomDto other = await Scenario.CreateRoomAsync(admin, "OTHER");
        Assert.Equal(409, (await admin.PutAsync($"/api/rooms/{other.Id}", new RoomRequest(RoomType.LectureHall, "taken", "Main", 1, 60, 60))).Code);
    }

    [Fact]
    public async Task Update_KeepingItsOwnCodeInADifferentCase_Succeeds()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "SELF-1");
        Assert.Equal(200, (await admin.PutAsync($"/api/rooms/{room.Id}", new RoomRequest(RoomType.LectureHall, "self-1", "Main", 1, 60, 60))).Code);
    }

    [Fact]
    public async Task Update_UnknownRoom_Returns404()
        => Assert.Equal(404, (await (await AdminAsync()).PutAsync($"/api/rooms/{Guid.CreateVersion7()}", new RoomRequest(RoomType.Lab, "X1", "Main", 1, 10, 60))).Code);

    [Fact]
    public async Task Update_AsAnInstructor_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.PutAsync($"/api/rooms/{room.Id}", new RoomRequest(RoomType.LectureHall, room.Code, "Hacked", 1, 60, 60))).Code);
    }
}

public sealed class RoomDeleteTests : ServerTestBase
{
    [Fact]
    public async Task Delete_FreeRoom_Returns204AndTheRoomIsGone()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/rooms/{room.Id}")).Code);
        Assert.Equal(404, (await admin.GetAsync($"/api/rooms/{room.Id}")).Code);
    }

    [Fact]
    public async Task Delete_UnknownRoom_Returns404() => Assert.Equal(404, (await (await AdminAsync()).DeleteAsync($"/api/rooms/{Guid.CreateVersion7()}")).Code);

    [Fact]
    public async Task Delete_OccupiedRoom_Returns409()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        ApiResponse response = await admin.DeleteAsync($"/api/rooms/{room.Id}");
        Assert.Equal(409, response.Code);
        Assert.Contains("occupied", response.ProblemDetail);
    }

    [Fact]
    public async Task Delete_RoomWithUsageHistory_Returns409AndKeepsTheRoom()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Assert.Equal(200, (await phone.Client.PostAsync("/api/checkout")).Code);
        Assert.Equal(409, (await admin.DeleteAsync($"/api/rooms/{room.Id}")).Code);
        Assert.Equal(200, (await admin.GetAsync($"/api/rooms/{room.Id}")).Code);
    }

    [Fact]
    public async Task Delete_AsAnInstructor_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.DeleteAsync($"/api/rooms/{room.Id}")).Code);
    }

    [Fact]
    public async Task Delete_SecondCall_Returns404()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await admin.DeleteAsync($"/api/rooms/{room.Id}");
        Assert.Equal(404, (await admin.DeleteAsync($"/api/rooms/{room.Id}")).Code);
    }
}

public sealed class RoomQrTests : ServerTestBase
{
    [Fact]
    public async Task Qr_Svg_IsServedAsAValidSandboxedImage()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        ApiResponse response = await admin.GetAsync($"/api/rooms/{room.Id}/qr.svg");
        Assert.Equal(200, response.Code);
        Assert.Equal("image/svg+xml", response.ContentHeaders.ContentType!.MediaType);
        Assert.Contains("sandbox", response.Header("Content-Security-Policy"));
        Assert.Equal("svg", XDocument.Parse(response.Body).Root!.Name.LocalName);
    }

    [Fact]
    public async Task Qr_Regenerate_IssuesANewTokenAndKillsTheOldCode()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ApiResponse regenerated = await admin.PostAsync($"/api/rooms/{room.Id}/qr");
        Assert.Equal(200, regenerated.Code);
        QrCodeDto fresh = regenerated.As<QrCodeDto>();
        Assert.NotEqual(room.QrCode!.Token, fresh.Token);
        Assert.Equal(404, (await phone.CheckInAsync(room.QrCode.Token)).Code);
        Assert.Equal(200, (await phone.CheckInAsync(fresh.Token)).Code);
    }

    [Fact]
    public async Task Qr_Deactivate_Returns204AndNothingCanScanItAnyMore()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/rooms/{room.Id}/qr")).Code);
        Assert.Equal(404, (await phone.CheckInAsync(room.QrCode!.Token)).Code);
        Assert.Equal(409, (await admin.GetAsync($"/api/rooms/{room.Id}/qr.svg")).Code);
    }

    [Fact]
    public async Task Qr_RegenerateAfterDeactivation_BringsTheCodeBack()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await admin.DeleteAsync($"/api/rooms/{room.Id}/qr");
        await admin.PostAsync($"/api/rooms/{room.Id}/qr");
        Assert.Equal(200, (await admin.GetAsync($"/api/rooms/{room.Id}/qr.svg")).Code);
    }

    [Fact]
    public async Task Qr_Svg_AsAnInstructor_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.GetAsync($"/api/rooms/{room.Id}/qr.svg")).Code);
    }

    [Fact] public async Task Qr_Svg_UnknownRoom_Returns404() => Assert.Equal(404, (await (await AdminAsync()).GetAsync($"/api/rooms/{Guid.CreateVersion7()}/qr.svg")).Code);

    [Fact]
    public async Task Qr_Regenerate_AsAnInstructor_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.PostAsync($"/api/rooms/{room.Id}/qr")).Code);
    }
}
