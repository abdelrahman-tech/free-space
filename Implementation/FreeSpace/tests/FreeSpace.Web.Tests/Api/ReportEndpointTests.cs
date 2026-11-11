using FreeSpace.Domain.Users;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

/// <summary>
/// Reports bucket minutes by campus-local day, so these tests pin the server clock to a known campus wall-clock time
/// on "campus tomorrow" (in the future, because the HTTP client's cookie jar judges cookie expiry by the real clock).
/// </summary>
public abstract class ReportTestBase : ServerTestBase
{
    protected static readonly TimeZoneInfo Campus = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    protected static readonly DateOnly CampusDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Campus).DateTime).AddDays(1);

    protected virtual TimeOnly CampusClockTime => new(10, 0);

    protected override DateTimeOffset? ClockStart
        => new DateTimeOffset(DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(CampusDay.ToDateTime(CampusClockTime), Campus), DateTimeKind.Utc));

    protected static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd");

    protected static GenerateReportRequest Period(DateOnly from, DateOnly to) => new(from, to);

    protected async Task<TestPhone> PhoneInsideRoomAsync(ApiClient admin, RoomDto room)
    {
        TestPhone phone = await ReadyPhoneAsync(admin);
        Assert.Equal(200, (await phone.CheckInAsync(room.QrCode!.Token)).Code);
        return phone;
    }

    protected Task<ApiResponse> AddSlotAsync(ApiClient admin, RoomDto room, string start, string end)
        => admin.PostAsync("/api/schedule", new ScheduleSlotRequest(room.Id, CampusDay.DayOfWeek, TimeOnly.Parse(start), TimeOnly.Parse(end), "CS101", CampusDay.AddDays(-30), CampusDay.AddDays(30)));
}

public sealed class ReportGenerateTests : ReportTestBase
{
    [Fact]
    public async Task Generate_NoActivity_ReturnsAnEmptyReportWithZeroUtilization()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay));
        Assert.Equal(201, response.Code);
        ReportDto report = response.As<ReportDto>();
        Assert.Equal($"/api/reports/{report.Id}", response.Header("Location"));
        Assert.Empty(report.Entries);
        Assert.Equal(0, report.TotalScheduledMinutes);
        Assert.Equal(0.0, report.UtilizationRate);
        Assert.Equal(Server.Clock.GetUtcNow(), report.GeneratedAt);
    }

    [Fact]
    public async Task Generate_ClosedSession_CountsItsMinutesOnTheCampusDay()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(45));
        await phone.Client.PostAsync("/api/checkout");
        ReportEntryDto entry = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>().Entries.Single();
        Assert.Equal(room.Id, entry.RoomId);
        Assert.Equal(CampusDay, entry.Date);
        Assert.Equal(45, entry.ActualMinutes);
        Assert.Equal(0, entry.ScheduledMinutes);
        Assert.Equal(45, entry.VarianceMinutes);
    }

    [Fact]
    public async Task Generate_ScheduledSlotWithoutUse_ReportsFullyUnusedTime()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        Assert.Equal(201, (await AddSlotAsync(admin, room, "09:00", "10:30")).Code);
        ReportDto report = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>();
        ReportEntryDto entry = report.Entries.Single();
        Assert.Equal(90, entry.ScheduledMinutes);
        Assert.Equal(0, entry.ActualMinutes);
        Assert.Equal(-90, entry.VarianceMinutes);
        Assert.Equal(0.0, report.UtilizationRate);
    }

    [Fact]
    public async Task Generate_ScheduledAndUsed_ComputesTheUtilizationRate()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await AddSlotAsync(admin, room, "10:00", "12:00");
        TestPhone phone = await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(60));
        await phone.Client.PostAsync("/api/checkout");
        ReportDto report = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>();
        Assert.Equal(120, report.TotalScheduledMinutes);
        Assert.Equal(60, report.TotalActualMinutes);
        Assert.Equal(0.5, report.UtilizationRate);
    }

    [Fact]
    public async Task Generate_StillRunningSession_IsNotCountedUntilItEnds()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Empty((await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>().Entries);
        await phone.Client.PostAsync("/api/checkout");
        Assert.Equal(20, (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>().TotalActualMinutes);
    }

    [Fact]
    public async Task Generate_PeriodThatExcludesTheDay_IgnoresThatDaysActivity()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(30));
        await phone.Client.PostAsync("/api/checkout");
        Assert.Empty((await admin.PostAsync("/api/reports", Period(CampusDay.AddDays(1), CampusDay.AddDays(5)))).As<ReportDto>().Entries);
        Assert.Empty((await admin.PostAsync("/api/reports", Period(CampusDay.AddDays(-5), CampusDay.AddDays(-1)))).As<ReportDto>().Entries);
    }

    [Fact]
    public async Task Generate_EndBeforeStart_Returns400NamingTheEndDate()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay.AddDays(-1)));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty("to", out _));
    }

    [Fact]
    public async Task Generate_ExactlyThreeHundredSixtySixDays_IsAcceptedAndOneMoreIsRejected()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(201, (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay.AddDays(365)))).Code);
        Assert.Equal(400, (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay.AddDays(366)))).Code);
    }

    [Fact]
    public async Task Generate_DatesOutsideTheSupportedWindow_Return400()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(400, (await admin.PostAsync("/api/reports", Period(new DateOnly(1999, 12, 31), new DateOnly(2000, 1, 2)))).Code);
        Assert.Equal(400, (await admin.PostAsync("/api/reports", Period(new DateOnly(2100, 12, 30), new DateOnly(2101, 1, 1)))).Code);
        Assert.Equal(201, (await admin.PostAsync("/api/reports", Period(new DateOnly(2000, 1, 1), new DateOnly(2000, 1, 1)))).Code);
    }

    [Fact]
    public async Task Generate_MalformedDatesOrBody_Return400()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(400, (await admin.PostRawAsync("/api/reports", "{\"from\":\"yesterday\",\"to\":\"2026-11-01\"}")).Code);
        Assert.Equal(400, (await admin.PostRawAsync("/api/reports", "{\"from\":\"2026-02-30\",\"to\":\"2026-03-01\"}")).Code);
        Assert.Equal(400, (await admin.PostRawAsync("/api/reports", "")).Code);
    }
}

public sealed class ReportCampusDayTests : ReportTestBase
{
    protected override TimeOnly CampusClockTime => new(23, 30);

    [Fact]
    public async Task Generate_SessionAcrossCampusMidnight_IsSplitBetweenTheTwoDays()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(60));                     // 23:30 -> 00:30 campus time
        await phone.Client.PostAsync("/api/checkout");
        ReportDto report = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay.AddDays(1)))).As<ReportDto>();
        Assert.Equal([30, 30], report.Entries.OrderBy(entry => entry.Date).Select(entry => entry.ActualMinutes));
        Assert.Equal(60, report.TotalActualMinutes);
    }

    [Fact]
    public async Task Generate_ReportCoveringOnlyTheFirstDay_CountsOnlyThatDaysShare()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(60));
        await phone.Client.PostAsync("/api/checkout");
        ReportEntryDto entry = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>().Entries.Single();
        Assert.Equal(30, entry.ActualMinutes);
    }

    [Fact]
    public async Task Generate_ReportCoveringOnlyTheSecondDay_CountsOnlyThatDaysShare()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(60));
        await phone.Client.PostAsync("/api/checkout");
        ReportEntryDto entry = (await admin.PostAsync("/api/reports", Period(CampusDay.AddDays(1), CampusDay.AddDays(1)))).As<ReportDto>().Entries.Single();
        Assert.Equal(CampusDay.AddDays(1), entry.Date);
        Assert.Equal(30, entry.ActualMinutes);
    }

    [Fact]
    public async Task Generate_CheckOutExactlyAtMidnight_BelongsEntirelyToTheEarlierDay()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(30));                     // exactly 00:00 campus time
        await phone.Client.PostAsync("/api/checkout");
        ReportDto report = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay.AddDays(1)))).As<ReportDto>();
        ReportEntryDto entry = report.Entries.Single();
        Assert.Equal(CampusDay, entry.Date);
        Assert.Equal(30, entry.ActualMinutes);
    }

    [Fact]
    public async Task Generate_AutoClosedOverrunningSession_IsCountedUpToItsExpectedEnd()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 20);
        await PhoneInsideRoomAsync(admin, room);
        Server.Clock.Advance(TimeSpan.FromMinutes(50));                     // the timer runs 30 minutes late
        await Server.Service<FreeSpace.Application.Occupancy.AutoCheckoutScheduler>().TickAsync(CancellationToken.None);
        Assert.Equal(20, (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>().TotalActualMinutes);
    }
}

public sealed class ReportAccessTests : ReportTestBase
{
    [Fact]
    public async Task Access_InstructorWithoutViewReports_IsForbiddenEverywhere()
    {
        ApiClient admin = await AdminAsync();
        ReportDto existing = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>();
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.PostAsync("/api/reports", Period(CampusDay, CampusDay))).Code);
        Assert.Equal(403, (await instructor.GetAsync("/api/reports")).Code);
        Assert.Equal(403, (await instructor.GetAsync($"/api/reports/{existing.Id}")).Code);
    }

    [Fact]
    public async Task Access_Anonymous_Gets401Everywhere()
    {
        ApiClient anonymous = Anonymous();
        Assert.Equal(401, (await anonymous.PostAsync("/api/reports", Period(CampusDay, CampusDay))).Code);
        Assert.Equal(401, (await anonymous.GetAsync("/api/reports")).Code);
        Assert.Equal(401, (await anonymous.GetAsync($"/api/reports/{Guid.NewGuid()}")).Code);
    }

    [Fact]
    public async Task Access_InstructorGrantedViewReports_CanUseThemAtOnce()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto user) = await NewInstructorSessionAsync(admin);
        await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewReports]));
        Assert.Equal(201, (await instructor.PostAsync("/api/reports", Period(CampusDay, CampusDay))).Code);
    }

    [Fact]
    public async Task Access_AdminWithoutViewReports_IsForbidden()
    {
        ApiClient admin = await AdminAsync();
        UserDto limited = await Scenario.CreateAdminAsync(admin, permissionCodes: [PermissionCodes.ViewRooms]);
        ApiClient client = await SignedInAsync(limited.Username);
        Assert.Equal(403, (await client.GetAsync("/api/reports")).Code);
    }

    [Fact]
    public async Task Access_ReportsAreNotCacheable() => Assert.Equal("no-store", (await (await AdminAsync()).GetAsync("/api/reports")).Header("Cache-Control"));
}

public sealed class ReportReadTests : ReportTestBase
{
    [Fact]
    public async Task Read_StoredReport_EqualsTheOneReturnedByGenerate()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await AddSlotAsync(admin, room, "08:00", "09:00");
        ReportDto generated = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay.AddDays(7)))).As<ReportDto>();
        ReportDto fetched = (await admin.GetAsync($"/api/reports/{generated.Id}")).As<ReportDto>();
        Assert.Equal(generated.Id, fetched.Id);
        Assert.Equal(generated.GeneratedAt, fetched.GeneratedAt);               // survives storage because the clock is microsecond-exact
        Assert.Equal(generated.PeriodStart, fetched.PeriodStart);
        Assert.Equal(generated.TotalScheduledMinutes, fetched.TotalScheduledMinutes);
        Assert.Equal(generated.Entries.Select(entry => (entry.RoomId, entry.Date, entry.ScheduledMinutes)), fetched.Entries.Select(entry => (entry.RoomId, entry.Date, entry.ScheduledMinutes)));
    }

    [Fact]
    public async Task Read_UnknownReport_Returns404() => Assert.Equal(404, (await (await AdminAsync()).GetAsync($"/api/reports/{Guid.NewGuid()}")).Code);

    [Fact]
    public async Task Read_ListReturnsNewestFirstWithSummariesOnly()
    {
        ApiClient admin = await AdminAsync();
        ReportDto first = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay))).As<ReportDto>();
        Server.Clock.Advance(TimeSpan.FromMinutes(1));
        ReportDto second = (await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay.AddDays(1)))).As<ReportDto>();
        ApiResponse response = await admin.GetAsync("/api/reports");
        List<ReportSummaryDto> summaries = response.As<List<ReportSummaryDto>>();
        Assert.Equal([second.Id, first.Id], summaries.Select(summary => summary.Id));
        Assert.False(response.Body.Contains("\"entries\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Read_ListLimitParameter_CapsTheNumberOfSummaries()
    {
        ApiClient admin = await AdminAsync();
        for (int index = 0; index < 3; index++)
        {
            await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay));
            Server.Clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(2, (await admin.GetAsync("/api/reports?limit=2")).As<List<ReportSummaryDto>>().Count);
        Assert.Equal(3, (await admin.GetAsync("/api/reports")).As<List<ReportSummaryDto>>().Count);
    }

    [Fact]
    public async Task Read_ListLimitOutsideOneToOneHundred_Returns400()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(400, (await admin.GetAsync("/api/reports?limit=0")).Code);
        Assert.Equal(400, (await admin.GetAsync("/api/reports?limit=101")).Code);
        Assert.Equal(400, (await admin.GetAsync("/api/reports?limit=-1")).Code);
        Assert.Equal(200, (await admin.GetAsync("/api/reports?limit=100")).Code);
    }

    [Fact]
    public async Task Read_ListSummaryCountsEntriesAndTotals()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        await AddSlotAsync(admin, room, "08:00", "09:00");
        await admin.PostAsync("/api/reports", Period(CampusDay, CampusDay.AddDays(14)));
        ReportSummaryDto summary = (await admin.GetAsync("/api/reports")).As<List<ReportSummaryDto>>().Single();
        Assert.Equal(3, summary.EntryCount);                                      // the weekday occurs on days 0, 7 and 14
        Assert.Equal(180, summary.TotalScheduledMinutes);
    }

    [Fact]
    public async Task Read_ListNonNumericLimit_Returns400() => Assert.Equal(400, (await (await AdminAsync()).GetAsync("/api/reports?limit=many")).Code);
}
