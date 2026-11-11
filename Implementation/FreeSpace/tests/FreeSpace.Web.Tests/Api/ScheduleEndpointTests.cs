using FreeSpace.Domain.Rooms;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class ScheduleAddTests : ServerTestBase
{
    private static ScheduleSlotRequest Slot(Guid roomId, string start = "08:30", string end = "10:00", DayOfWeek day = DayOfWeek.Monday, string? course = "CS101")
        => new(roomId, day, TimeOnly.Parse(start), TimeOnly.Parse(end), course, new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31));

    [Fact]
    public async Task Add_ValidSlot_Returns201WithTimesAsHoursAndMinutes()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        ApiResponse response = await admin.PostAsync("/api/schedule", Slot(room.Id));
        Assert.Equal(201, response.Code);
        Assert.Contains("\"startTime\":\"08:30\"", response.Body);
        Assert.Contains("\"endTime\":\"10:00\"", response.Body);
        Assert.Contains("\"dayOfWeek\":\"monday\"", response.Body);
        Assert.Equal(90, response.As<ScheduleSlotDto>().DurationMinutes);
    }

    [Fact]
    public async Task Add_TimesWithSeconds_AreAcceptedWhenTheyAreWholeMinutes()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        ApiResponse response = await admin.PostRawAsync("/api/schedule", $"{{\"roomId\":\"{room.Id}\",\"dayOfWeek\":\"sunday\",\"startTime\":\"09:00:00\",\"endTime\":\"10:00:00\",\"effectiveFrom\":\"2026-10-01\",\"effectiveTo\":\"2026-10-31\"}}");
        Assert.Equal(201, response.Code);
        Assert.Equal(DayOfWeek.Sunday, response.As<ScheduleSlotDto>().DayOfWeek);
    }

    [Fact]
    public async Task Add_MalformedTimes_Return400()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        foreach (string badTime in new[] { "8:30", "25:00", "noon", "09:00:30.5" })
        {
            ApiResponse response = await admin.PostRawAsync("/api/schedule", $"{{\"roomId\":\"{room.Id}\",\"dayOfWeek\":\"monday\",\"startTime\":\"{badTime}\",\"endTime\":\"23:00\",\"effectiveFrom\":\"2026-10-01\",\"effectiveTo\":\"2026-10-31\"}}");
            Assert.Equal(400, response.Code);
        }
    }

    [Fact]
    public async Task Add_EndNotAfterStart_Returns400()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        Assert.Equal(400, (await admin.PostAsync("/api/schedule", Slot(room.Id, "10:00", "10:00"))).Code);
    }

    [Fact]
    public async Task Add_OverlappingSlotInTheSameRoom_Returns409NamingTheClash()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await admin.PostAsync("/api/schedule", Slot(room.Id, "08:30", "10:00"));
        ApiResponse clash = await admin.PostAsync("/api/schedule", Slot(room.Id, "09:59", "11:00", course: "CS202"));
        Assert.Equal(409, clash.Code);
        Assert.Contains("08:30-10:00", clash.ProblemDetail);
    }

    [Fact]
    public async Task Add_BackToBackSlots_AreNotAnOverlap()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await admin.PostAsync("/api/schedule", Slot(room.Id, "08:30", "10:00"));
        Assert.Equal(201, (await admin.PostAsync("/api/schedule", Slot(room.Id, "10:00", "11:30"))).Code);
    }

    [Fact]
    public async Task Add_UnknownRoom_Returns404() => Assert.Equal(404, (await (await AdminAsync()).PostAsync("/api/schedule", Slot(Guid.CreateVersion7()))).Code);

    [Fact]
    public async Task Add_AsAnInstructor_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.PostAsync("/api/schedule", Slot(room.Id))).Code);
    }

    [Fact]
    public async Task Add_TermEndingBeforeItStarts_Returns400()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        ApiResponse response = await admin.PostAsync("/api/schedule", Slot(room.Id) with { EffectiveFrom = new DateOnly(2026, 12, 31), EffectiveTo = new DateOnly(2026, 10, 1) });
        Assert.Equal(400, response.Code);
    }
}

public sealed class ScheduleListTests : ServerTestBase
{
    private async Task<ScheduleSlotDto> AddAsync(ApiClient admin, Guid roomId, DayOfWeek day, int hour)
        => (await admin.PostAsync("/api/schedule", new ScheduleSlotRequest(roomId, day, new TimeOnly(hour, 0), new TimeOnly(hour + 1, 0), "C" + hour,
            new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31)))).As<ScheduleSlotDto>();

    [Fact]
    public async Task List_WithoutFilter_ReturnsEverySlot()
    {
        ApiClient admin = await AdminAsync();
        RoomDto first = await Scenario.CreateRoomAsync(admin);
        RoomDto second = await Scenario.CreateRoomAsync(admin);
        await AddAsync(admin, first.Id, DayOfWeek.Monday, 9);
        await AddAsync(admin, second.Id, DayOfWeek.Monday, 9);
        Assert.Equal(2, (await admin.GetAsync("/api/schedule")).Json.GetArrayLength());
    }

    [Fact]
    public async Task List_FilteredByRoom_ReturnsOnlyThatRoomsSlots()
    {
        ApiClient admin = await AdminAsync();
        RoomDto first = await Scenario.CreateRoomAsync(admin);
        RoomDto second = await Scenario.CreateRoomAsync(admin);
        await AddAsync(admin, first.Id, DayOfWeek.Monday, 9);
        await AddAsync(admin, second.Id, DayOfWeek.Tuesday, 9);
        ScheduleSlotDto[] listed = (await admin.GetAsync($"/api/schedule?roomId={second.Id}")).As<ScheduleSlotDto[]>();
        Assert.Equal(second.Id, Assert.Single(listed).RoomId);
    }

    [Fact]
    public async Task List_IsOrderedByWeekdayThenStartTimeWithSundayLast()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await AddAsync(admin, room.Id, DayOfWeek.Sunday, 8);
        await AddAsync(admin, room.Id, DayOfWeek.Tuesday, 14);
        await AddAsync(admin, room.Id, DayOfWeek.Monday, 16);
        await AddAsync(admin, room.Id, DayOfWeek.Tuesday, 9);
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Tuesday, DayOfWeek.Sunday },
            (await admin.GetAsync("/api/schedule")).As<ScheduleSlotDto[]>().Select(slot => slot.DayOfWeek).ToArray());
    }

    [Fact]
    public async Task List_AnInstructorWithViewRoomsMayRead()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await AddAsync(admin, room.Id, DayOfWeek.Monday, 9);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(1, (await instructor.GetAsync("/api/schedule")).Json.GetArrayLength());
    }

    [Fact] public async Task List_WithoutASession_Returns401() => Assert.Equal(401, (await Anonymous().GetAsync("/api/schedule")).Code);

    [Fact]
    public async Task List_MalformedRoomId_Returns400()
        => Assert.Equal(400, (await (await AdminAsync()).GetAsync("/api/schedule?roomId=banana")).Code);
}

public sealed class ScheduleDeleteTests : ServerTestBase
{
    private async Task<ScheduleSlotDto> AddSlotAsync(ApiClient admin)
    {
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        return (await admin.PostAsync("/api/schedule", new ScheduleSlotRequest(room.Id, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(10, 0), null,
            new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31)))).As<ScheduleSlotDto>();
    }

    [Fact]
    public async Task Delete_ExistingSlot_Returns204AndItDisappears()
    {
        ApiClient admin = await AdminAsync();
        ScheduleSlotDto slot = await AddSlotAsync(admin);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/schedule/{slot.Id}")).Code);
        Assert.Equal(0, (await admin.GetAsync("/api/schedule")).Json.GetArrayLength());
    }

    [Fact] public async Task Delete_UnknownSlot_Returns404() => Assert.Equal(404, (await (await AdminAsync()).DeleteAsync($"/api/schedule/{Guid.CreateVersion7()}")).Code);

    [Fact]
    public async Task Delete_SecondCall_Returns404()
    {
        ApiClient admin = await AdminAsync();
        ScheduleSlotDto slot = await AddSlotAsync(admin);
        await admin.DeleteAsync($"/api/schedule/{slot.Id}");
        Assert.Equal(404, (await admin.DeleteAsync($"/api/schedule/{slot.Id}")).Code);
    }

    [Fact]
    public async Task Delete_AsAnInstructor_Returns403AndKeepsTheSlot()
    {
        ApiClient admin = await AdminAsync();
        ScheduleSlotDto slot = await AddSlotAsync(admin);
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.DeleteAsync($"/api/schedule/{slot.Id}")).Code);
        Assert.Equal(1, (await admin.GetAsync("/api/schedule")).Json.GetArrayLength());
    }

    [Fact] public async Task Delete_WithoutASession_Returns401() => Assert.Equal(401, (await Anonymous().DeleteAsync($"/api/schedule/{Guid.CreateVersion7()}")).Code);
}
