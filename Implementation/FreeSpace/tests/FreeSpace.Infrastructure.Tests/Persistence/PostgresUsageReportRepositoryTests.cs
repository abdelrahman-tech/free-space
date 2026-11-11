using FreeSpace.Application.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public abstract class UsageReportTestBase : DatabaseTestBase
{
    protected static readonly DateOnly PeriodStart = new(2026, 10, 1);
    protected static readonly DateOnly PeriodEnd = new(2026, 10, 31);

    protected static UsageReport Report(IEnumerable<UsageReportEntry> entries, DateTimeOffset? generatedAt = null, Guid? id = null,
        DateOnly? start = null, DateOnly? end = null)
        => new(id ?? Guid.CreateVersion7(), start ?? PeriodStart, end ?? PeriodEnd, generatedAt ?? Samples.Now, entries);

    protected static UsageReportEntry Entry(Room room, int day, int scheduled = 90, int actual = 60)
        => new(room.Id, new DateOnly(2026, 10, day), scheduled, actual);
}

public sealed class PostgresUsageReportRepositoryAddTests : UsageReportTestBase
{
    [Fact]
    public async Task Add_ReportWithEntries_RoundTripsEverything()
    {
        Room first = await SeedRoomAsync();
        Room second = await SeedRoomAsync();
        UsageReport report = Report([Entry(first, 5, 120, 100), Entry(second, 5, 60, 0), Entry(first, 6, 0, 45)], Samples.Now.AddMinutes(7));
        await Reports.AddAsync(report, None);
        UsageReport loaded = (await Reports.FindByIdAsync(report.Id, None))!;
        Assert.Equal(PeriodStart, loaded.PeriodStart);
        Assert.Equal(PeriodEnd, loaded.PeriodEnd);
        Assert.Equal(Samples.Now.AddMinutes(7), loaded.GeneratedAt);
        Assert.Equal(3, loaded.Entries.Count);
        Assert.Equal(180, loaded.TotalScheduledMinutes());
        Assert.Equal(145, loaded.TotalActualMinutes());
    }

    [Fact]
    public async Task Add_ReportWithoutEntries_IsStoredWithAnEmptyList()
    {
        UsageReport report = Report([]);
        await Reports.AddAsync(report, None);
        Assert.Empty((await Reports.FindByIdAsync(report.Id, None))!.Entries);
    }

    [Fact]
    public async Task Add_SingleDayPeriod_IsAccepted()
    {
        Room room = await SeedRoomAsync();
        UsageReport report = Report([Entry(room, 15)], start: new DateOnly(2026, 10, 15), end: new DateOnly(2026, 10, 15));
        await Reports.AddAsync(report, None);
        UsageReport loaded = (await Reports.FindByIdAsync(report.Id, None))!;
        Assert.Equal(loaded.PeriodStart, loaded.PeriodEnd);
    }

    [Fact]
    public async Task Add_EntryForAnUnknownRoom_ThrowsNotFoundAndRollsTheWholeReportBack()
    {
        Room real = await SeedRoomAsync();
        UsageReport report = Report([Entry(real, 3), new UsageReportEntry(Guid.CreateVersion7(), new DateOnly(2026, 10, 4), 30, 30)]);
        await Assert.ThrowsAsync<NotFoundException>(() => Reports.AddAsync(report, None));
        Assert.Null(await Reports.FindByIdAsync(report.Id, None));
        Assert.Empty(await Reports.ListRecentAsync(10, None));
    }

    [Fact]
    public async Task Add_UnknownRoomInALaterBatch_StillRollsEarlierBatchesBack()
    {
        Room real = await SeedRoomAsync();
        DateOnly start = new(2020, 1, 1);
        List<UsageReportEntry> entries = Enumerable.Range(0, 1000).Select(offset => new UsageReportEntry(real.Id, start.AddDays(offset), 1, 1)).ToList();
        entries.Add(new UsageReportEntry(Guid.CreateVersion7(), start, 1, 1));                 // lands in the second INSERT
        UsageReport report = new(Guid.CreateVersion7(), start, start.AddDays(1000), Samples.Now, entries);
        await Assert.ThrowsAsync<NotFoundException>(() => Reports.AddAsync(report, None));
        Assert.Null(await Reports.FindByIdAsync(report.Id, None));
    }

    [Fact]
    public async Task Add_DuplicateReportIdentifier_ThrowsConflictAndKeepsTheOriginal()
    {
        Room room = await SeedRoomAsync();
        UsageReport original = Report([Entry(room, 2)]);
        await Reports.AddAsync(original, None);
        UsageReport impostor = Report([Entry(room, 9), Entry(room, 10)], id: original.Id);
        await Assert.ThrowsAsync<ConflictException>(() => Reports.AddAsync(impostor, None));
        Assert.Equal(1, (await Reports.FindByIdAsync(original.Id, None))!.Entries.Count);
    }

    [Fact]
    public async Task Add_MaximumMinutesPerDay_AreStored()
    {
        Room room = await SeedRoomAsync();
        UsageReport report = Report([new UsageReportEntry(room.Id, new DateOnly(2026, 10, 2), UsageReportEntry.MaximumMinutesPerDay, UsageReportEntry.MaximumMinutesPerDay)]);
        await Reports.AddAsync(report, None);
        Assert.Equal(1500, (await Reports.FindByIdAsync(report.Id, None))!.Entries.Single().ActualMinutes);
    }

    [Fact] public async Task Add_Null_ThrowsArgumentNull() => await Assert.ThrowsAsync<ArgumentNullException>(() => Reports.AddAsync(null!, None));
}

public sealed class PostgresUsageReportRepositoryAddBatchTests : UsageReportTestBase
{
    [Theory]
    [InlineData(1)]
    [InlineData(999)]
    [InlineData(1000)]
    [InlineData(1001)]
    [InlineData(2500)]
    public async Task Add_ManyEntries_AreInsertedInBatchesWithoutLoss(int entryCount)
    {
        // The repository inserts 1000 rows per statement; 999/1000/1001 sit on the batch boundary.
        Room room = await SeedRoomAsync();
        DateOnly start = new(2020, 1, 1);
        UsageReport report = new(Guid.CreateVersion7(), start, start.AddDays(entryCount), Samples.Now,
            Enumerable.Range(0, entryCount).Select(offset => new UsageReportEntry(room.Id, start.AddDays(offset), offset % 1500, (offset * 7) % 1500)));
        await Reports.AddAsync(report, None);
        UsageReport loaded = (await Reports.FindByIdAsync(report.Id, None))!;
        Assert.Equal(entryCount, loaded.Entries.Count);
        Assert.Equal(report.TotalScheduledMinutes(), loaded.TotalScheduledMinutes());
        Assert.Equal(report.TotalActualMinutes(), loaded.TotalActualMinutes());
    }
}

public sealed class PostgresUsageReportRepositoryFindTests : UsageReportTestBase
{
    [Fact] public async Task FindById_Unknown_ReturnsNull() => Assert.Null(await Reports.FindByIdAsync(Guid.CreateVersion7(), None));
    [Fact] public async Task FindById_EmptyGuid_ReturnsNull() => Assert.Null(await Reports.FindByIdAsync(Guid.Empty, None));

    [Fact]
    public async Task FindById_EntriesComeBackOrderedByDateThenRoom()
    {
        Room first = await SeedRoomAsync();
        Room second = await SeedRoomAsync();
        UsageReport report = Report([Entry(second, 9), Entry(first, 9), Entry(first, 3), Entry(second, 1)]);
        await Reports.AddAsync(report, None);
        UsageReport loaded = (await Reports.FindByIdAsync(report.Id, None))!;
        Assert.Equal(new[] { (1, second.Id), (3, first.Id), (9, first.Id), (9, second.Id) },
            loaded.Entries.Select(entry => (entry.Date.Day, entry.RoomId)).ToArray());
    }

    [Fact]
    public async Task FindById_DoesNotMixEntriesOfDifferentReports()
    {
        Room room = await SeedRoomAsync();
        UsageReport one = Report([Entry(room, 1), Entry(room, 2)]);
        UsageReport two = Report([Entry(room, 3)]);
        await Reports.AddAsync(one, None);
        await Reports.AddAsync(two, None);
        Assert.Equal(2, (await Reports.FindByIdAsync(one.Id, None))!.Entries.Count);
        Assert.Equal(1, (await Reports.FindByIdAsync(two.Id, None))!.Entries.Count);
    }

    [Fact]
    public async Task FindById_ZeroMinuteEntries_AreKeptNotDropped()
    {
        Room room = await SeedRoomAsync();
        UsageReport report = Report([Entry(room, 4, 0, 0)]);
        await Reports.AddAsync(report, None);
        UsageReportEntry entry = (await Reports.FindByIdAsync(report.Id, None))!.Entries.Single();
        Assert.Equal(0, entry.ScheduledMinutes);
        Assert.Equal(0, entry.ActualMinutes);
    }

    [Fact]
    public async Task FindById_LoadedReport_ComputesItsUtilisationFromTheStoredMinutes()
    {
        Room room = await SeedRoomAsync();
        UsageReport report = Report([Entry(room, 4, 200, 100), Entry(room, 5, 100, 50)]);
        await Reports.AddAsync(report, None);
        Assert.Equal(0.5, (await Reports.FindByIdAsync(report.Id, None))!.UtilizationRate());
    }

    [Fact]
    public async Task FindById_GeneratedAtKeepsMicrosecondPrecision()
    {
        UsageReport report = Report([], Samples.Now.AddTicks(1230));                            // 123 µs
        await Reports.AddAsync(report, None);
        Assert.Equal(Samples.Now.AddTicks(1230), (await Reports.FindByIdAsync(report.Id, None))!.GeneratedAt);
    }
}

public sealed class PostgresUsageReportRepositoryListRecentTests : UsageReportTestBase
{
    [Fact] public async Task ListRecent_NoReports_ReturnsEmpty() => Assert.Empty(await Reports.ListRecentAsync(10, None));

    [Fact]
    public async Task ListRecent_NewestFirst()
    {
        UsageReport oldest = Report([], Samples.Now.AddDays(-2));
        UsageReport newest = Report([], Samples.Now);
        UsageReport middle = Report([], Samples.Now.AddDays(-1));
        foreach (UsageReport report in new[] { middle, oldest, newest }) await Reports.AddAsync(report, None);
        Assert.Equal(new[] { newest.Id, middle.Id, oldest.Id }, (await Reports.ListRecentAsync(10, None)).Select(report => report.Id).ToArray());
    }

    [Fact]
    public async Task ListRecent_LimitKeepsTheNewest()
    {
        List<UsageReport> reports = Enumerable.Range(0, 5).Select(day => Report([], Samples.Now.AddDays(day))).ToList();
        foreach (UsageReport report in reports) await Reports.AddAsync(report, None);
        IReadOnlyList<UsageReport> recent = await Reports.ListRecentAsync(2, None);
        Assert.Equal(new[] { reports[4].Id, reports[3].Id }, recent.Select(report => report.Id).ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public async Task ListRecent_NonPositiveLimit_ReturnsEmpty(int limit)
    {
        await Reports.AddAsync(Report([]), None);
        Assert.Empty(await Reports.ListRecentAsync(limit, None));
    }

    [Fact]
    public async Task ListRecent_SameGenerationInstant_IsOrderedByDescendingIdentifier()
    {
        // Explicit identifiers: Guid.CreateVersion7 is not guaranteed to be monotonic within one millisecond.
        UsageReport first = Report([], Samples.Now, Guid.Parse("00000000-0000-7000-8000-000000000001"));
        UsageReport second = Report([], Samples.Now, Guid.Parse("00000000-0000-7000-8000-000000000002"));
        await Reports.AddAsync(first, None);
        await Reports.AddAsync(second, None);
        Assert.Equal(new[] { second.Id, first.Id }, (await Reports.ListRecentAsync(10, None)).Select(report => report.Id).ToArray());
    }

    [Fact]
    public async Task ListRecent_IncludesEachReportsEntries()
    {
        Room room = await SeedRoomAsync();
        await Reports.AddAsync(Report([Entry(room, 1), Entry(room, 2)], Samples.Now), None);
        await Reports.AddAsync(Report([Entry(room, 3)], Samples.Now.AddHours(1)), None);
        Assert.Equal(new[] { 1, 2 }, (await Reports.ListRecentAsync(10, None)).Select(report => report.Entries.Count).ToArray());
    }

    [Fact]
    public async Task ListRecent_LimitLargerThanTheCount_ReturnsEverything()
    {
        await Reports.AddAsync(Report([]), None);
        await Reports.AddAsync(Report([], Samples.Now.AddMinutes(1)), None);
        Assert.Equal(2, (await Reports.ListRecentAsync(int.MaxValue, None)).Count);
    }
}
