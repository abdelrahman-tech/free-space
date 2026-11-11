using FreeSpace.Domain.Common;
using FreeSpace.Domain.Usage;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class OccupancySessionTests
{
    private static readonly Guid RoomId = Guid.CreateVersion7();
    private static readonly Guid InstructorId = Guid.CreateVersion7();
    private static readonly Guid DeviceId = Guid.CreateVersion7();

    private static OccupancySession Active(int minutes = 90) => OccupancySession.Start(RoomId, InstructorId, DeviceId, TestData.Now, minutes);

    private static OccupancySession Rebuild(
        DateTimeOffset? checkIn = null, DateTimeOffset? expectedEnd = null, DateTimeOffset? checkOut = null, CheckOutType? type = null, Guid? id = null, Guid? deviceId = null)
    {
        DateTimeOffset start = checkIn ?? TestData.Now;
        return new OccupancySession(id ?? Guid.CreateVersion7(), RoomId, InstructorId, deviceId ?? DeviceId, start, expectedEnd ?? start.AddMinutes(60), checkOut, type);
    }

    // ---- Start -----------------------------------------------------------------------------------------------------
    [Fact] public void Start_SetsTheExpectedEndFromTheDuration() => Assert.Equal(TestData.Now.AddMinutes(90), Active(90).ExpectedEndTime);
    [Fact] public void Start_BeginsActiveWithNoCheckOut() { OccupancySession session = Active(); Assert.True(session.IsActive()); Assert.Null(session.CheckOutTime); Assert.Null(session.CheckOutType); }
    [Fact] public void Start_AcceptsTheMinimumOfOneMinute() => Assert.Equal(TestData.Now.AddMinutes(1), Active(1).ExpectedEndTime);
    [Fact] public void Start_AcceptsTheMaximumOfEightHours() => Assert.Equal(TestData.Now.AddHours(8), Active(480).ExpectedEndTime);
    [Fact] public void Start_RejectsZeroMinutes() => Assert.Equal("durationMinutes", TestData.ValidationParameter(() => Active(0)));
    [Fact] public void Start_RejectsMoreThanEightHours() => Assert.Equal("durationMinutes", TestData.ValidationParameter(() => Active(481)));
    [Fact] public void Start_RejectsAnEmptyRoomId() => Assert.Equal("roomId", TestData.ValidationParameter(() => OccupancySession.Start(Guid.Empty, InstructorId, DeviceId, TestData.Now, 60)));
    [Fact] public void Start_GeneratesANewIdEachTime() => Assert.NotEqual(Active().Id, Active().Id);

    // ---- Constructor -----------------------------------------------------------------------------------------------
    [Fact] public void Constructor_RejectsExpectedEndEqualToCheckIn() => Assert.Equal("expectedEndTime", TestData.ValidationParameter(() => Rebuild(expectedEnd: TestData.Now)));
    [Fact] public void Constructor_RejectsExpectedEndBeforeCheckIn() => Assert.Equal("expectedEndTime", TestData.ValidationParameter(() => Rebuild(expectedEnd: TestData.Now.AddMinutes(-1))));
    [Fact] public void Constructor_RejectsACheckOutTimeWithoutAType() => Assert.Equal("checkOutType", TestData.ValidationParameter(() => Rebuild(checkOut: TestData.Now.AddMinutes(5))));
    [Fact] public void Constructor_RejectsATypeWithoutACheckOutTime() => Assert.Equal("checkOutType", TestData.ValidationParameter(() => Rebuild(type: CheckOutType.Manual)));
    [Fact] public void Constructor_RejectsACheckOutBeforeTheCheckIn() => Assert.Equal("checkOutTime", TestData.ValidationParameter(() => Rebuild(checkOut: TestData.Now.AddSeconds(-1), type: CheckOutType.Manual)));
    [Fact] public void Constructor_AcceptsACheckOutAtTheSameInstantAsCheckIn() => Assert.False(Rebuild(checkOut: TestData.Now, type: CheckOutType.Manual).IsActive());
    [Fact] public void Constructor_RejectsAnUndefinedCheckOutType() => Assert.Equal("checkOutType", TestData.ValidationParameter(() => Rebuild(checkOut: TestData.Now.AddMinutes(1), type: (CheckOutType)9)));
    [Fact] public void Constructor_RejectsAnEmptyId() => Assert.Equal("id", TestData.ValidationParameter(() => Rebuild(id: Guid.Empty)));
    [Fact] public void Constructor_RejectsAnEmptyDeviceId() => Assert.Equal("deviceId", TestData.ValidationParameter(() => Rebuild(deviceId: Guid.Empty)));

    // ---- IsActive --------------------------------------------------------------------------------------------------
    [Fact] public void IsActive_IsTrueForAFreshSession() => Assert.True(Active().IsActive());
    [Fact] public void IsActive_IsFalseAfterClose() { OccupancySession session = Active(); session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(5)); Assert.False(session.IsActive()); }
    [Fact] public void IsActive_IsFalseForAClosedSessionLoadedFromStorage() => Assert.False(Rebuild(checkOut: TestData.Now.AddMinutes(5), type: CheckOutType.Auto).IsActive());
    [Fact] public void IsActive_StaysTrueEvenAfterTheExpectedEndUntilSomeoneClosesIt() => Assert.True(Active(10).IsActive());
    [Fact] public void IsActive_IsFalseAfterAnAutomaticClose() { OccupancySession session = Active(); session.Close(CheckOutType.Auto, session.ExpectedEndTime); Assert.False(session.IsActive()); }

    // ---- IsExpired -------------------------------------------------------------------------------------------------
    [Fact] public void IsExpired_IsFalseBeforeTheEnd() => Assert.False(Active(60).IsExpired(TestData.Now.AddMinutes(30)));
    [Fact] public void IsExpired_IsTrueExactlyAtTheEnd() => Assert.True(Active(60).IsExpired(TestData.Now.AddMinutes(60)));
    [Fact] public void IsExpired_IsFalseOneTickBeforeTheEnd() => Assert.False(Active(60).IsExpired(TestData.Now.AddMinutes(60).AddTicks(-1)));
    [Fact] public void IsExpired_IsTrueAfterTheEnd() => Assert.True(Active(60).IsExpired(TestData.Now.AddHours(5)));
    [Fact] public void IsExpired_IsNeverTrueForAClosedSession() { OccupancySession session = Active(60); session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(10)); Assert.False(session.IsExpired(TestData.Now.AddDays(1))); }
    [Fact] public void IsExpired_IsFalseAtTheCheckInInstant() => Assert.False(Active(1).IsExpired(TestData.Now));
    [Fact] public void IsExpired_ComparesInstantsAcrossOffsets() => Assert.True(Active(60).IsExpired(TestData.Now.AddMinutes(60).ToOffset(TimeSpan.FromHours(-7))));

    // ---- Close -----------------------------------------------------------------------------------------------------
    [Fact] public void Close_RecordsTimeAndType() { OccupancySession session = Active(); session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(20)); Assert.Equal(TestData.Now.AddMinutes(20), session.CheckOutTime); Assert.Equal(CheckOutType.Manual, session.CheckOutType); }
    [Fact] public void Close_AcceptsAnAutomaticCheckOut() { OccupancySession session = Active(); session.Close(CheckOutType.Auto, session.ExpectedEndTime); Assert.Equal(CheckOutType.Auto, session.CheckOutType); }
    [Fact] public void Close_ASecondCloseThrows() { OccupancySession session = Active(); session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(1)); Assert.Throws<InvalidStateException>(() => session.Close(CheckOutType.Auto, TestData.Now.AddMinutes(2))); }
    [Fact] public void Close_ASecondCloseKeepsTheFirstOutcome() { OccupancySession session = Active(); session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(1)); try { session.Close(CheckOutType.Auto, TestData.Now.AddMinutes(2)); } catch (InvalidStateException) { } Assert.Equal(CheckOutType.Manual, session.CheckOutType); }
    [Fact] public void Close_RejectsATimeBeforeTheCheckIn() => Assert.Equal("at", TestData.ValidationParameter(() => Active().Close(CheckOutType.Manual, TestData.Now.AddTicks(-1))));
    [Fact] public void Close_AcceptsTheCheckInInstant() { OccupancySession session = Active(); session.Close(CheckOutType.Manual, TestData.Now); Assert.Equal(0, session.ActualMinutes()); }
    [Fact] public void Close_RejectsAnUndefinedType() => Assert.Equal("type", TestData.ValidationParameter(() => Active().Close((CheckOutType)0, TestData.Now.AddMinutes(1))));
    [Fact] public void Close_AFailedCloseLeavesTheSessionActive() { OccupancySession session = Active(); try { session.Close(CheckOutType.Manual, TestData.Now.AddHours(-1)); } catch (DomainValidationException) { } Assert.True(session.IsActive()); }
    [Fact] public void Close_AllowsALateManualCheckOutAfterTheExpectedEnd() { OccupancySession session = Active(60); session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(75)); Assert.Equal(75, session.ActualMinutes()); }

    // ---- ActualMinutes ---------------------------------------------------------------------------------------------
    private static int MinutesFor(TimeSpan duration) { OccupancySession session = Active(480); session.Close(CheckOutType.Manual, TestData.Now + duration); return session.ActualMinutes(); }
    [Fact] public void ActualMinutes_IsSixtyForAnHour() => Assert.Equal(60, MinutesFor(TimeSpan.FromHours(1)));
    [Fact] public void ActualMinutes_IsZeroForAnInstantCheckOut() => Assert.Equal(0, MinutesFor(TimeSpan.Zero));
    [Fact] public void ActualMinutes_RoundsDownBelowHalfAMinute() => Assert.Equal(0, MinutesFor(TimeSpan.FromSeconds(29)));
    [Fact] public void ActualMinutes_RoundsHalfAMinuteUp() => Assert.Equal(1, MinutesFor(TimeSpan.FromSeconds(30)));
    [Fact] public void ActualMinutes_NinetySecondsRoundsToTwo() => Assert.Equal(2, MinutesFor(TimeSpan.FromSeconds(90)));
    [Fact] public void ActualMinutes_EightyNineSecondsRoundsToOne() => Assert.Equal(1, MinutesFor(TimeSpan.FromSeconds(89)));
    [Fact] public void ActualMinutes_ThrowsForAnActiveSession() => Assert.Throws<InvalidStateException>(() => Active().ActualMinutes());
    [Fact] public void ActualMinutes_CoversAFullEightHourSession() => Assert.Equal(480, MinutesFor(TimeSpan.FromHours(8)));
    [Fact] public void ActualMinutes_WorksAcrossMidnightAndOffsets()
    {
        DateTimeOffset checkIn = new(2026, 10, 31, 23, 30, 0, TimeSpan.FromHours(2));
        OccupancySession session = OccupancySession.Start(RoomId, InstructorId, DeviceId, checkIn, 120);
        session.Close(CheckOutType.Manual, new DateTimeOffset(2026, 11, 1, 0, 45, 0, TimeSpan.FromHours(2)));
        Assert.Equal(75, session.ActualMinutes());
    }
}

public sealed class UsageReportEntryTests
{
    private static readonly Guid RoomId = Guid.CreateVersion7();
    private static readonly DateOnly Day = new(2026, 10, 31);

    [Fact] public void Constructor_StoresAllValues() { UsageReportEntry entry = new(RoomId, Day, 90, 60); Assert.Equal((RoomId, Day, 90, 60), (entry.RoomId, entry.Date, entry.ScheduledMinutes, entry.ActualMinutes)); }
    [Fact] public void Constructor_RejectsAnEmptyRoomId() => Assert.Equal("roomId", TestData.ValidationParameter(() => new UsageReportEntry(Guid.Empty, Day, 0, 0)));
    [Fact] public void Constructor_AcceptsZeroMinutes() => Assert.Equal(0, new UsageReportEntry(RoomId, Day, 0, 0).ScheduledMinutes);
    [Fact] public void Constructor_AcceptsAFullDayOfMinutes() => Assert.Equal(1440, new UsageReportEntry(RoomId, Day, 1440, 1440).ActualMinutes);
    [Fact] public void Constructor_AcceptsATwentyFiveHourDay_WhenClocksFallBack() => Assert.Equal(1500, new UsageReportEntry(RoomId, Day, 1500, 1500).ActualMinutes);
    [Fact] public void Constructor_RejectsNegativeScheduledMinutes() => Assert.Equal("scheduledMinutes", TestData.ValidationParameter(() => new UsageReportEntry(RoomId, Day, -1, 0)));
    [Fact] public void Constructor_RejectsMoreScheduledMinutesThanTheLongestDay() => Assert.Equal("scheduledMinutes", TestData.ValidationParameter(() => new UsageReportEntry(RoomId, Day, 1501, 0)));
    [Fact] public void Constructor_RejectsNegativeActualMinutes() => Assert.Equal("actualMinutes", TestData.ValidationParameter(() => new UsageReportEntry(RoomId, Day, 0, -1)));
    [Fact] public void Constructor_RejectsMoreActualMinutesThanTheLongestDay() => Assert.Equal("actualMinutes", TestData.ValidationParameter(() => new UsageReportEntry(RoomId, Day, 0, 1501)));

    [Fact] public void VarianceMinutes_IsZeroWhenUsageMatchesTheSchedule() => Assert.Equal(0, new UsageReportEntry(RoomId, Day, 60, 60).VarianceMinutes());
    [Fact] public void VarianceMinutes_IsPositiveForOverrun() => Assert.Equal(30, new UsageReportEntry(RoomId, Day, 60, 90).VarianceMinutes());
    [Fact] public void VarianceMinutes_IsNegativeForUnderuse() => Assert.Equal(-60, new UsageReportEntry(RoomId, Day, 60, 0).VarianceMinutes());
    [Fact] public void VarianceMinutes_HandlesUnscheduledFullDayUse() => Assert.Equal(1440, new UsageReportEntry(RoomId, Day, 0, 1440).VarianceMinutes());
    [Fact] public void VarianceMinutes_HandlesTheMostNegativeCase() => Assert.Equal(-1440, new UsageReportEntry(RoomId, Day, 1440, 0).VarianceMinutes());
}

public sealed class UsageReportTests
{
    private static readonly Guid RoomA = Guid.CreateVersion7();
    private static readonly Guid RoomB = Guid.CreateVersion7();
    private static readonly DateOnly Start = new(2026, 10, 1);
    private static readonly DateOnly End = new(2026, 10, 31);

    private static UsageReport Report(params UsageReportEntry[] entries) => new(Guid.CreateVersion7(), Start, End, TestData.Now, entries);
    private static UsageReportEntry Entry(Guid room, int day, int scheduled, int actual) => new(room, new DateOnly(2026, 10, day), scheduled, actual);

    // ---- Constructor -----------------------------------------------------------------------------------------------
    [Fact] public void Constructor_AcceptsAValidReport() => Assert.Equal(2, Report(Entry(RoomA, 1, 60, 50), Entry(RoomA, 2, 60, 55)).Entries.Count);
    [Fact] public void Constructor_RejectsAnEmptyId() => Assert.Equal("id", TestData.ValidationParameter(() => new UsageReport(Guid.Empty, Start, End, TestData.Now, [])));
    [Fact] public void Constructor_RejectsAnEndBeforeTheStart() => Assert.Equal("periodEnd", TestData.ValidationParameter(() => new UsageReport(Guid.NewGuid(), End, Start, TestData.Now, [])));
    [Fact] public void Constructor_AcceptsASingleDayPeriodWithBoundaryEntries() => Assert.Equal(1, new UsageReport(Guid.NewGuid(), Start, Start, TestData.Now, [Entry(RoomA, 1, 10, 10)]).Entries.Count);
    [Fact] public void Constructor_RejectsNullEntries() => Assert.Throws<ArgumentNullException>(() => new UsageReport(Guid.NewGuid(), Start, End, TestData.Now, null!));
    [Fact] public void Constructor_RejectsANullEntry() => Assert.Equal("entries", TestData.ValidationParameter(() => Report(Entry(RoomA, 1, 1, 1), null!)));
    [Fact] public void Constructor_RejectsAnEntryBeforeThePeriod() => Assert.Equal("entries", TestData.ValidationParameter(() => new UsageReport(Guid.NewGuid(), Start, End, TestData.Now, [new UsageReportEntry(RoomA, Start.AddDays(-1), 1, 1)])));
    [Fact] public void Constructor_RejectsAnEntryAfterThePeriod() => Assert.Equal("entries", TestData.ValidationParameter(() => new UsageReport(Guid.NewGuid(), Start, End, TestData.Now, [new UsageReportEntry(RoomA, End.AddDays(1), 1, 1)])));
    [Fact] public void Constructor_RejectsDuplicateRoomAndDate() => Assert.Equal("entries", TestData.ValidationParameter(() => Report(Entry(RoomA, 5, 1, 1), Entry(RoomA, 5, 2, 2))));
    [Fact] public void Constructor_AcceptsAnEmptyReport() => Assert.Empty(Report().Entries);

    // ---- Totals ----------------------------------------------------------------------------------------------------
    [Fact] public void TotalScheduledMinutes_IsZeroForAnEmptyReport() => Assert.Equal(0, Report().TotalScheduledMinutes());
    [Fact] public void TotalScheduledMinutes_SumsAcrossRoomsAndDays() => Assert.Equal(180, Report(Entry(RoomA, 1, 60, 0), Entry(RoomB, 1, 60, 0), Entry(RoomA, 2, 60, 0)).TotalScheduledMinutes());
    [Fact] public void TotalScheduledMinutes_HandlesAFullMonthOfFullDays() => Assert.Equal(31 * 1440, new UsageReport(Guid.NewGuid(), Start, End, TestData.Now, Enumerable.Range(1, 31).Select(day => Entry(RoomA, day, 1440, 0))).TotalScheduledMinutes());
    [Fact] public void TotalScheduledMinutes_IgnoresActualMinutes() => Assert.Equal(10, Report(Entry(RoomA, 1, 10, 999)).TotalScheduledMinutes());
    [Fact] public void TotalScheduledMinutes_CountsZeroEntriesAsZero() => Assert.Equal(0, Report(Entry(RoomA, 1, 0, 5), Entry(RoomA, 2, 0, 5)).TotalScheduledMinutes());

    [Fact] public void TotalActualMinutes_IsZeroForAnEmptyReport() => Assert.Equal(0, Report().TotalActualMinutes());
    [Fact] public void TotalActualMinutes_SumsAcrossRoomsAndDays() => Assert.Equal(75, Report(Entry(RoomA, 1, 0, 30), Entry(RoomB, 1, 0, 25), Entry(RoomA, 2, 0, 20)).TotalActualMinutes());
    [Fact] public void TotalActualMinutes_IgnoresScheduledMinutes() => Assert.Equal(7, Report(Entry(RoomA, 1, 500, 7)).TotalActualMinutes());
    [Fact] public void TotalActualMinutes_CountsUnscheduledUse() => Assert.Equal(45, Report(Entry(RoomA, 1, 0, 45)).TotalActualMinutes());
    [Fact] public void TotalActualMinutes_HandlesAFullMonthOfFullDays() => Assert.Equal(31 * 1440, new UsageReport(Guid.NewGuid(), Start, End, TestData.Now, Enumerable.Range(1, 31).Select(day => Entry(RoomA, day, 0, 1440))).TotalActualMinutes());

    // ---- UtilizationRate -------------------------------------------------------------------------------------------
    [Fact] public void UtilizationRate_IsZeroWhenNothingWasScheduled() => Assert.Equal(0.0, Report(Entry(RoomA, 1, 0, 120)).UtilizationRate(), 6);
    [Fact] public void UtilizationRate_IsZeroForAnEmptyReport() => Assert.Equal(0.0, Report().UtilizationRate(), 6);
    [Fact] public void UtilizationRate_IsHalfForHalfUsage() => Assert.Equal(0.5, Report(Entry(RoomA, 1, 100, 50)).UtilizationRate(), 6);
    [Fact] public void UtilizationRate_IsOneForExactUsage() => Assert.Equal(1.0, Report(Entry(RoomA, 1, 100, 100)).UtilizationRate(), 6);
    [Fact] public void UtilizationRate_CanExceedOneWhenRoomsAreUsedBeyondTheSchedule() => Assert.Equal(1.5, Report(Entry(RoomA, 1, 100, 150)).UtilizationRate(), 6);
    [Fact] public void UtilizationRate_UsesTotalsNotAveragesOfEntries() => Assert.Equal(0.25, Report(Entry(RoomA, 1, 300, 0), Entry(RoomA, 2, 100, 100)).UtilizationRate(), 6);

    // ---- Entries ---------------------------------------------------------------------------------------------------
    [Fact] public void Entries_PreserveTheirOrder() { UsageReportEntry first = Entry(RoomA, 3, 1, 1); UsageReportEntry second = Entry(RoomA, 1, 1, 1); Assert.Same(second, Report(first, second).Entries[1]); }
    [Fact] public void Entries_CannotBeCastBackToAMutableList() => Assert.False(Report(Entry(RoomA, 1, 1, 1)).Entries is List<UsageReportEntry>);
    [Fact] public void Entries_RejectMutationThroughTheListInterface() => Assert.Throws<NotSupportedException>(() => ((IList<UsageReportEntry>)Report(Entry(RoomA, 1, 1, 1)).Entries).Add(Entry(RoomA, 2, 1, 1)));
    [Fact]
    public void Entries_AreCopiedFromTheSourceSequence()
    {
        List<UsageReportEntry> source = [Entry(RoomA, 1, 1, 1)];
        UsageReport report = new(Guid.NewGuid(), Start, End, TestData.Now, source);
        source.Add(Entry(RoomA, 2, 1, 1));
        Assert.Equal(1, report.Entries.Count);
    }
    [Fact] public void Entries_ExposeThePeriodAndGenerationTime() { UsageReport report = Report(); Assert.Equal((Start, End, TestData.Now), (report.PeriodStart, report.PeriodEnd, report.GeneratedAt)); }
}

public sealed class CheckOutTypeTests
{
    [Theory]
    [InlineData(CheckOutType.Manual, 1)]
    [InlineData(CheckOutType.Auto, 2)]
    public void CheckOutType_ValuesMatchTheDatabaseMapping(CheckOutType type, int expected) => Assert.Equal(expected, (int)type);
    [Fact] public void CheckOutType_ZeroIsUndefined() => Assert.False(Enum.IsDefined((CheckOutType)0));
    [Fact] public void CheckOutType_ThreeIsUndefined() => Assert.False(Enum.IsDefined((CheckOutType)3));
    [Fact] public void CheckOutType_HasExactlyTwoMembers() => Assert.Equal(2, Enum.GetValues<CheckOutType>().Length);
}
