using FreeSpace.Application.Common;
using FreeSpace.Application.Reports;
using FreeSpace.Application.Rooms;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Reports;

internal static class ReportFixtures
{
    /// <summary>Cairo is UTC+2 in winter and UTC+3 in summer; these helpers keep the tests readable.</summary>
    public static DateTimeOffset CairoWinter(int month, int day, int hour, int minute = 0, int second = 0) => new(2026, month, day, hour, minute, second, TimeSpan.FromHours(2));

    public static DateTimeOffset CairoSummer(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.FromHours(3));

    public static OccupancySession Closed(Guid roomId, DateTimeOffset checkIn, DateTimeOffset checkOut)
        => new(Guid.CreateVersion7(), roomId, Guid.CreateVersion7(), Guid.CreateVersion7(), checkIn, checkIn.AddMinutes(60), checkOut, CheckOutType.Manual);

    public static ScheduleSlotData Slot(Guid roomId, DayOfWeek day, string start, string end, DateOnly? from = null, DateOnly? to = null)
        => new(roomId, day, TimeOnly.Parse(start), TimeOnly.Parse(end), "CS101", from ?? new DateOnly(2026, 1, 1), to ?? new DateOnly(2026, 12, 31));

    public static UsageReportEntry EntryFor(UsageReport report, Guid roomId, DateOnly date) => report.Entries.Single(entry => entry.RoomId == roomId && entry.Date == date);
}

public sealed class ReportServiceGenerateTests
{
    private static readonly DateOnly Monday = new(2026, 11, 2);
    private readonly TestWorld _world = new();

    private Task<UsageReport> ReportAsync(DateOnly from, DateOnly to) => _world.ReportService.GenerateUsageReportAsync(_world.AdminActor, from, to, CancellationToken.None);
    private Task AddSlotAsync(Guid roomId, DayOfWeek day, string start, string end, DateOnly? from = null, DateOnly? to = null) => _world.ScheduleService.AddSlotAsync(_world.AdminActor, ReportFixtures.Slot(roomId, day, start, end, from, to), CancellationToken.None);

    [Fact]
    public async Task GenerateUsageReportAsync_ScheduledButUnusedRoom_ShowsScheduledMinutesAndZeroActual()
    {
        LectureHall hall = _world.AddHall();
        await AddSlotAsync(hall.Id, DayOfWeek.Monday, "08:00", "10:00");
        UsageReportEntry entry = Assert.Single((await ReportAsync(Monday, Monday.AddDays(6))).Entries);
        Assert.Equal(120, entry.ScheduledMinutes);
        Assert.Equal(0, entry.ActualMinutes);
        Assert.Equal(Monday, entry.Date);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_UnscheduledUse_ShowsActualMinutesAgainstZeroScheduled()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 10), ReportFixtures.CairoWinter(11, 2, 11, 30)));
        UsageReportEntry entry = Assert.Single((await ReportAsync(Monday, Monday)).Entries);
        Assert.Equal(0, entry.ScheduledMinutes);
        Assert.Equal(90, entry.ActualMinutes);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_ScheduledAndUsed_AreCombinedIntoOneEntry()
    {
        LectureHall hall = _world.AddHall();
        await AddSlotAsync(hall.Id, DayOfWeek.Monday, "08:00", "10:00");
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 8, 15), ReportFixtures.CairoWinter(11, 2, 9, 45)));
        UsageReport report = await ReportAsync(Monday, Monday);
        UsageReportEntry entry = Assert.Single(report.Entries);
        Assert.Equal((120, 90, -30), (entry.ScheduledMinutes, entry.ActualMinutes, entry.VarianceMinutes()));
        Assert.Equal(0.75, report.UtilizationRate());
    }

    [Fact]
    public async Task GenerateUsageReportAsync_TwoSlotsAndTwoSessionsOnTheSameDay_AreSummed()
    {
        LectureHall hall = _world.AddHall();
        await AddSlotAsync(hall.Id, DayOfWeek.Monday, "08:00", "09:00");
        await AddSlotAsync(hall.Id, DayOfWeek.Monday, "13:00", "15:00");
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 8), ReportFixtures.CairoWinter(11, 2, 8, 40)));
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 13), ReportFixtures.CairoWinter(11, 2, 14)));
        UsageReportEntry entry = Assert.Single((await ReportAsync(Monday, Monday)).Entries);
        Assert.Equal((180, 100), (entry.ScheduledMinutes, entry.ActualMinutes));
    }

    [Fact]
    public async Task GenerateUsageReportAsync_SlotOutsideItsEffectiveDates_IsIgnored()
    {
        LectureHall hall = _world.AddHall();
        await AddSlotAsync(hall.Id, DayOfWeek.Monday, "08:00", "10:00", from: new DateOnly(2026, 9, 1), to: new DateOnly(2026, 10, 31));
        Assert.Empty((await ReportAsync(Monday, Monday.AddDays(6))).Entries);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_ActiveSessions_AreNotCountedUntilTheyEnd()
    {
        LectureHall hall = _world.AddHall();
        _world.SeedSession(hall, _world.AddInstructor(), 60, ReportFixtures.CairoWinter(11, 2, 10));
        Assert.Empty((await ReportAsync(Monday, Monday)).Entries);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_NoDataAtAll_StoresAnEmptyReport()
    {
        UsageReport report = await ReportAsync(Monday, Monday.AddDays(30));
        Assert.Empty(report.Entries);
        Assert.Equal(0.0, report.UtilizationRate());
        Assert.NotNull(await _world.Reports.FindByIdAsync(report.Id, CancellationToken.None));
    }

    [Fact]
    public async Task GenerateUsageReportAsync_EntriesAreOrderedByDateThenRoom()
    {
        LectureHall first = _world.AddHall("A-1");
        LectureHall second = _world.AddHall("A-2");
        await AddSlotAsync(second.Id, DayOfWeek.Tuesday, "08:00", "09:00");
        await AddSlotAsync(first.Id, DayOfWeek.Tuesday, "08:00", "09:00");
        await AddSlotAsync(first.Id, DayOfWeek.Monday, "08:00", "09:00");
        UsageReport report = await ReportAsync(Monday, Monday.AddDays(1));
        Assert.Equal([Monday, Monday.AddDays(1), Monday.AddDays(1)], report.Entries.Select(entry => entry.Date).ToArray());
        Assert.True(report.Entries[1].RoomId.CompareTo(report.Entries[2].RoomId) < 0);
    }

    [Fact] public async Task GenerateUsageReportAsync_InstructorCaller_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.ReportService.GenerateUsageReportAsync(TestWorld.ActorFor(_world.AddInstructor()), Monday, Monday, CancellationToken.None));
    [Fact] public async Task GenerateUsageReportAsync_AdministratorWithoutViewReports_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.ReportService.GenerateUsageReportAsync(TestWorld.ActorFor(_world.AddAdmin("admin.rooms", PermissionCodes.ManageRooms)), Monday, Monday, CancellationToken.None));
}

public sealed class ReportServiceRangeTests
{
    private static readonly DateOnly Monday = new(2026, 11, 2);
    private readonly TestWorld _world = new();

    private Task<UsageReport> ReportAsync(DateOnly from, DateOnly to) => _world.ReportService.GenerateUsageReportAsync(_world.AdminActor, from, to, CancellationToken.None);

    [Fact] public async Task GenerateUsageReportAsync_EndBeforeStart_IsRejected() => Assert.Equal("to", await TestData.ValidationParameterAsync(() => ReportAsync(Monday, Monday.AddDays(-1))));
    [Fact] public async Task GenerateUsageReportAsync_SingleDay_IsAccepted() => Assert.Equal(Monday, (await ReportAsync(Monday, Monday)).PeriodStart);
    [Fact] public async Task GenerateUsageReportAsync_ExactlyThreeHundredSixtySixDays_IsAccepted() => Assert.Equal(Monday.AddDays(365), (await ReportAsync(Monday, Monday.AddDays(365))).PeriodEnd);
    [Fact] public async Task GenerateUsageReportAsync_ThreeHundredSixtySevenDays_IsRejected() => Assert.Equal("to", await TestData.ValidationParameterAsync(() => ReportAsync(Monday, Monday.AddDays(366))));
    [Fact] public async Task GenerateUsageReportAsync_StartBeforeTheYearTwoThousand_IsRejected() => Assert.Equal("from", await TestData.ValidationParameterAsync(() => ReportAsync(new DateOnly(1999, 12, 31), new DateOnly(2000, 1, 2))));
    [Fact] public async Task GenerateUsageReportAsync_EndAfterTheYearTwentyOneHundred_IsRejected() => Assert.Equal("from", await TestData.ValidationParameterAsync(() => ReportAsync(new DateOnly(2100, 12, 30), new DateOnly(2101, 1, 1))));
    [Fact] public async Task GenerateUsageReportAsync_TheVeryFirstSupportedDay_Works() => Assert.Empty((await ReportAsync(ReportService.EarliestDate, ReportService.EarliestDate)).Entries);
    [Fact] public async Task GenerateUsageReportAsync_TheVeryLastSupportedDay_Works() => Assert.Empty((await ReportAsync(ReportService.LatestDate, ReportService.LatestDate)).Entries);
    [Fact] public async Task GenerateUsageReportAsync_DateOnlyExtremes_AreRejectedInsteadOfCrashing() => Assert.Equal("from", await TestData.ValidationParameterAsync(() => ReportAsync(DateOnly.MinValue, DateOnly.MaxValue)));

    [Fact]
    public async Task GenerateUsageReportAsync_CustomMaximumDays_IsHonoured()
    {
        TestWorld world = new();
        ReportService service = new(world.Schedule, world.Occupancy, world.Reports, world.Clock, new ReportOptions(MaximumDays: 7));
        await service.GenerateUsageReportAsync(world.AdminActor, Monday, Monday.AddDays(6), CancellationToken.None);
        Assert.Equal("to", await TestData.ValidationParameterAsync(() => service.GenerateUsageReportAsync(world.AdminActor, Monday, Monday.AddDays(7), CancellationToken.None)));
    }
}

public sealed class ReportServiceSplittingTests
{
    private readonly TestWorld _world = new();

    private Task<UsageReport> ReportAsync(DateOnly from, DateOnly to) => _world.ReportService.GenerateUsageReportAsync(_world.AdminActor, from, to, CancellationToken.None);

    [Fact]
    public async Task GenerateUsageReportAsync_SessionAcrossLocalMidnight_IsSplitBetweenTheTwoDays()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 23, 30), ReportFixtures.CairoWinter(11, 3, 0, 45)));
        UsageReport report = await ReportAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3));
        Assert.Equal(30, ReportFixtures.EntryFor(report, hall.Id, new DateOnly(2026, 11, 2)).ActualMinutes);
        Assert.Equal(45, ReportFixtures.EntryFor(report, hall.Id, new DateOnly(2026, 11, 3)).ActualMinutes);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_CheckOutExactlyAtLocalMidnight_BelongsEntirelyToThePreviousDay()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 23), ReportFixtures.CairoWinter(11, 3, 0)));
        UsageReport report = await ReportAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3));
        Assert.Equal(60, Assert.Single(report.Entries).ActualMinutes);
        Assert.Equal(new DateOnly(2026, 11, 2), report.Entries[0].Date);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_CheckInExactlyAtLocalMidnight_BelongsToTheNewDay()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 3, 0), ReportFixtures.CairoWinter(11, 3, 1)));
        Assert.Equal(new DateOnly(2026, 11, 3), Assert.Single((await ReportAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3))).Entries).Date);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_ReportWindowCutsASession_OnlyTheCoveredPieceIsCounted()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 23, 30), ReportFixtures.CairoWinter(11, 3, 0, 45)));
        UsageReportEntry entry = Assert.Single((await ReportAsync(new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 3))).Entries);
        Assert.Equal(45, entry.ActualMinutes);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_SessionSpanningSeveralDays_IsSplitIntoEveryDay()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 22), ReportFixtures.CairoWinter(11, 5, 2)));
        UsageReport report = await ReportAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 5));
        Assert.Equal([120, 1440, 1440, 120], report.Entries.Select(entry => entry.ActualMinutes).ToArray());
    }

    [Fact]
    public async Task GenerateUsageReportAsync_SessionCompletelyOutsideTheWindow_IsIgnored()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 10), ReportFixtures.CairoWinter(11, 2, 11)));
        Assert.Empty((await ReportAsync(new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 9))).Entries);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_UsageAfterUtcMidnightButBeforeCairoMidnight_StaysOnTheCairoDay()
    {
        LectureHall hall = _world.AddHall();
        // 00:30-01:30 Cairo on Nov 3 is 22:30-23:30 UTC on Nov 2: the UTC date is the wrong day.
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 3, 0, 30), ReportFixtures.CairoWinter(11, 3, 1, 30)));
        UsageReport report = await ReportAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3));
        Assert.Equal(new DateOnly(2026, 11, 3), Assert.Single(report.Entries).Date);
    }
}

public sealed class ReportServiceTimeZoneTests
{
    private readonly TestWorld _world = new();

    private Task<UsageReport> ReportAsync(DateOnly from, DateOnly to) => _world.ReportService.GenerateUsageReportAsync(_world.AdminActor, from, to, CancellationToken.None);

    [Fact]
    public async Task GenerateUsageReportAsync_SpringForwardDayHasTwentyThreeHours_ASessionAcrossItIsSplitCorrectly()
    {
        // Egypt skips 00:00-01:00 on Friday 2026-04-24, so that local day runs 22:00Z..21:00Z (23 hours).
        LectureHall hall = _world.AddHall();
        DateTimeOffset checkIn = new(2026, 4, 23, 22, 0, 0, TimeSpan.Zero);
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, checkIn, checkIn.AddHours(24)));
        UsageReport report = await ReportAsync(new DateOnly(2026, 4, 24), new DateOnly(2026, 4, 25));
        Assert.Equal(1380, ReportFixtures.EntryFor(report, hall.Id, new DateOnly(2026, 4, 24)).ActualMinutes);
        Assert.Equal(60, ReportFixtures.EntryFor(report, hall.Id, new DateOnly(2026, 4, 25)).ActualMinutes);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_TheNonExistentMidnightOfTheGapDay_DoesNotShiftTheDayBefore()
    {
        LectureHall hall = _world.AddHall();
        DateTimeOffset checkIn = new(2026, 4, 23, 20, 0, 0, TimeSpan.Zero); // 22:00 Cairo on Apr 23 (UTC+2)
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, checkIn, checkIn.AddHours(3)));  // ends 02:00 Cairo summer time on Apr 24
        UsageReport report = await ReportAsync(new DateOnly(2026, 4, 23), new DateOnly(2026, 4, 24));
        Assert.Equal(120, ReportFixtures.EntryFor(report, hall.Id, new DateOnly(2026, 4, 23)).ActualMinutes);
        Assert.Equal(60, ReportFixtures.EntryFor(report, hall.Id, new DateOnly(2026, 4, 24)).ActualMinutes);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_FallBackDayHasTwentyFiveHours_AFullDaySessionIsReportedInFull()
    {
        // Egypt repeats 23:00-24:00 on Thursday 2026-10-29: that local day runs 21:00Z (Oct 28) .. 22:00Z (Oct 29) = 25 hours.
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, new DateTimeOffset(2026, 10, 28, 21, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 29, 22, 0, 0, TimeSpan.Zero)));
        UsageReport report = await ReportAsync(new DateOnly(2026, 10, 29), new DateOnly(2026, 10, 29));
        Assert.Equal(1500, Assert.Single(report.Entries).ActualMinutes);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_ThirtySecondsRoundsUpToOneMinute_AndTwentyNineSecondsToNothing()
    {
        LectureHall hall = _world.AddHall();
        LectureHall other = _world.AddHall("A-2");
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 10), ReportFixtures.CairoWinter(11, 2, 10, 0, 30)));
        _world.Occupancy.Seed(ReportFixtures.Closed(other.Id, ReportFixtures.CairoWinter(11, 2, 10), ReportFixtures.CairoWinter(11, 2, 10, 0, 29)));
        UsageReport report = await ReportAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2));
        Assert.Equal(1, Assert.Single(report.Entries).ActualMinutes);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_ZeroLengthSession_IsIgnored()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 10), ReportFixtures.CairoWinter(11, 2, 10)));
        Assert.Empty((await ReportAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2))).Entries);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_SummerOffsetIsUsedInSummer_SoThe23ThirtySessionStaysOnItsOwnDay()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoSummer(7, 1, 23, 30), ReportFixtures.CairoSummer(7, 2, 0, 15)));
        UsageReport report = await ReportAsync(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 2));
        Assert.Equal([30, 15], report.Entries.Select(entry => entry.ActualMinutes).ToArray());
    }

    [Fact]
    public async Task GenerateUsageReportAsync_OverlappingLegacySlotsOnANormalDay_AreClampedToTwentyFourHours()
    {
        LectureHall hall = _world.AddHall();
        await SeedSlotDirectlyAsync(hall.Id, new DateOnly(2026, 11, 2), "00:00", "23:59");
        await SeedSlotDirectlyAsync(hall.Id, new DateOnly(2026, 11, 2), "00:00", "23:59");
        Assert.Equal(1440, Assert.Single((await ReportAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2))).Entries).ScheduledMinutes);
    }

    [Fact]
    public async Task GenerateUsageReportAsync_OverlappingLegacySlotsOnTheShortGapDay_AreClampedToTwentyThreeHours()
    {
        LectureHall hall = _world.AddHall();
        await SeedSlotDirectlyAsync(hall.Id, new DateOnly(2026, 4, 24), "00:00", "23:59");
        await SeedSlotDirectlyAsync(hall.Id, new DateOnly(2026, 4, 24), "00:00", "23:59");
        Assert.Equal(1380, Assert.Single((await ReportAsync(new DateOnly(2026, 4, 24), new DateOnly(2026, 4, 24))).Entries).ScheduledMinutes);
    }

    /// <summary>Bypasses the overlap check, like rows imported before the check existed.</summary>
    private Task SeedSlotDirectlyAsync(Guid roomId, DateOnly date, string start, string end)
        => _world.Schedule.AddAsync(new ScheduleSlot(Guid.CreateVersion7(), roomId, date.DayOfWeek, TimeOnly.Parse(start), TimeOnly.Parse(end), "OLD", date, date), CancellationToken.None);
}

public sealed class ReportServiceConstructorTests
{
    private static ReportService Create(TestWorld world, ReportOptions options) => new(world.Schedule, world.Occupancy, world.Reports, world.Clock, options);

    [Fact] public void Constructor_DefaultOptions_UseCairoAndThreeHundredSixtySixDays() { ReportOptions options = new(); Assert.Equal("Africa/Cairo", options.TimeZoneId); Assert.Equal(366, options.MaximumDays); }
    [Fact] public void Constructor_UnknownTimeZone_IsRejectedAtStartUp() => Assert.Equal("options", TestData.ValidationParameter(() => Create(new TestWorld(), new ReportOptions("Mars/Olympus_Mons"))));
    [Fact] public void Constructor_ZeroMaximumDays_IsRejected() => Assert.Equal("MaximumDays", TestData.ValidationParameter(() => Create(new TestWorld(), new ReportOptions(MaximumDays: 0))));
    [Fact] public void Constructor_MaximumDaysAboveTenYears_IsRejected() => Assert.Equal("MaximumDays", TestData.ValidationParameter(() => Create(new TestWorld(), new ReportOptions(MaximumDays: 3661))));
    [Fact] public void Constructor_MaximumDaysAtTheLimits_AreAccepted() { TestWorld world = new(); Assert.NotNull(Create(world, new ReportOptions(MaximumDays: 1))); Assert.NotNull(Create(world, new ReportOptions(MaximumDays: 3660))); }

    [Fact]
    public async Task Constructor_UtcZone_PutsTheMidnightBoundaryAtUtcInsteadOfCairo()
    {
        TestWorld world = new();
        LectureHall hall = world.AddHall();
        world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 3, 0, 30), ReportFixtures.CairoWinter(11, 3, 1, 30))); // 22:30-23:30 UTC on Nov 2
        UsageReport report = await Create(world, new ReportOptions("UTC")).GenerateUsageReportAsync(world.AdminActor, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3), CancellationToken.None);
        Assert.Equal(new DateOnly(2026, 11, 2), Assert.Single(report.Entries).Date);
    }
}

public sealed class ReportServiceGetTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task GetUsageReportAsync_ReturnsTheStoredReportWithItsEntries()
    {
        LectureHall hall = _world.AddHall();
        _world.Occupancy.Seed(ReportFixtures.Closed(hall.Id, ReportFixtures.CairoWinter(11, 2, 10), ReportFixtures.CairoWinter(11, 2, 11)));
        UsageReport created = await _world.ReportService.GenerateUsageReportAsync(_world.AdminActor, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2), CancellationToken.None);
        UsageReport fetched = await _world.ReportService.GetUsageReportAsync(_world.AdminActor, created.Id, CancellationToken.None);
        Assert.Equal(created.Id, fetched.Id);
        Assert.Equal(60, fetched.TotalActualMinutes());
    }

    [Fact] public async Task GetUsageReportAsync_UnknownReport_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.ReportService.GetUsageReportAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task GetUsageReportAsync_EmptyGuid_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.ReportService.GetUsageReportAsync(_world.AdminActor, Guid.Empty, CancellationToken.None));
    [Fact] public async Task GetUsageReportAsync_InstructorCaller_IsForbidden() { UsageReport report = await _world.ReportService.GenerateUsageReportAsync(_world.AdminActor, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2), CancellationToken.None); await Assert.ThrowsAsync<ForbiddenException>(() => _world.ReportService.GetUsageReportAsync(TestWorld.ActorFor(_world.AddInstructor()), report.Id, CancellationToken.None)); }
    [Fact] public async Task GetUsageReportAsync_StampsTheGenerationTime() { _world.Clock.Advance(TimeSpan.FromHours(3)); UsageReport report = await _world.ReportService.GenerateUsageReportAsync(_world.AdminActor, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2), CancellationToken.None); Assert.Equal(TestWorld.Start + TimeSpan.FromHours(3), (await _world.ReportService.GetUsageReportAsync(_world.AdminActor, report.Id, CancellationToken.None)).GeneratedAt); }
}

public sealed class ReportServiceListTests
{
    private readonly TestWorld _world = new();

    private async Task GenerateAsync(int count)
    {
        for (int index = 0; index < count; index++)
        {
            await _world.ReportService.GenerateUsageReportAsync(_world.AdminActor, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2), CancellationToken.None);
            _world.Clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    [Fact] public async Task ListUsageReportsAsync_NoReports_ReturnsAnEmptyList() => Assert.Empty(await _world.ReportService.ListUsageReportsAsync(_world.AdminActor, 10, CancellationToken.None));

    [Fact]
    public async Task ListUsageReportsAsync_IsNewestFirst()
    {
        await GenerateAsync(3);
        IReadOnlyList<UsageReport> reports = await _world.ReportService.ListUsageReportsAsync(_world.AdminActor, 10, CancellationToken.None);
        Assert.Equal(reports.OrderByDescending(report => report.GeneratedAt).Select(report => report.Id).ToArray(), reports.Select(report => report.Id).ToArray());
    }

    [Fact] public async Task ListUsageReportsAsync_LimitIsHonoured() { await GenerateAsync(5); Assert.Equal(2, (await _world.ReportService.ListUsageReportsAsync(_world.AdminActor, 2, CancellationToken.None)).Count); }
    [Fact] public void ListUsageReportsAsync_ZeroLimit_IsRejected() => Assert.Equal("limit", TestData.ValidationParameter(() => _world.ReportService.ListUsageReportsAsync(_world.AdminActor, 0, CancellationToken.None)));
    [Fact] public void ListUsageReportsAsync_LimitOfOneHundredOne_IsRejected() => Assert.Equal("limit", TestData.ValidationParameter(() => _world.ReportService.ListUsageReportsAsync(_world.AdminActor, 101, CancellationToken.None)));
    [Fact] public async Task ListUsageReportsAsync_LimitOfOneHundred_IsAccepted() => Assert.Empty(await _world.ReportService.ListUsageReportsAsync(_world.AdminActor, 100, CancellationToken.None));
    [Fact] public void ListUsageReportsAsync_InstructorCaller_IsForbidden() => Assert.Throws<ForbiddenException>(() => _world.ReportService.ListUsageReportsAsync(TestWorld.ActorFor(_world.AddInstructor()), 10, CancellationToken.None));
}

