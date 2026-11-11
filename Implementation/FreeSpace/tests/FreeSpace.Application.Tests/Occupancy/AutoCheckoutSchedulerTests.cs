using FreeSpace.Application.Occupancy;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Occupancy;

public sealed class AutoCheckoutSchedulerTests
{
    private static TestWorld WorldWith(int batchSize = 100, int intervalSeconds = 30) => new(autoCheckoutOptions: new AutoCheckoutOptions(intervalSeconds, batchSize));

    private static List<OccupancySession> SeedExpired(TestWorld world, int count, int minutes = 10)
    {
        List<OccupancySession> sessions = [];
        for (int index = 0; index < count; index++)
            sessions.Add(world.SeedSession(world.AddHall($"H-{index:000}"), world.AddInstructor($"dr.{index:000}"), minutes));
        world.Clock.Advance(TimeSpan.FromMinutes(minutes + 1));
        return sessions;
    }

    // ---- Constructor ----
    [Fact] public void Constructor_DefaultOptions_TickEveryThirtySecondsInBatchesOfAHundred() { AutoCheckoutOptions options = new(); Assert.Equal(30, options.IntervalSeconds); Assert.Equal(100, options.BatchSize); Assert.Equal(30, new TestWorld().Scheduler.IntervalSeconds); }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3601)]
    public void Constructor_IntervalOutsideOneToThreeThousandSixHundred_Throws(int seconds) => Assert.Equal("IntervalSeconds", TestData.ValidationParameter(() => WorldWith(intervalSeconds: seconds)));

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public void Constructor_BatchSizeOutsideOneToOneThousand_Throws(int batchSize) => Assert.Equal("BatchSize", TestData.ValidationParameter(() => WorldWith(batchSize: batchSize)));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3600, 1000)]
    public void Constructor_BoundaryValues_AreAccepted(int seconds, int batchSize) => Assert.Equal(seconds, WorldWith(batchSize, seconds).Scheduler.IntervalSeconds);

    // ---- TickAsync ----
    [Fact]
    public async Task TickAsync_NothingExpired_DoesNothing()
    {
        TestWorld world = new();
        world.SeedSession(world.AddHall(), world.AddInstructor(), 30);
        AutoCheckoutResult result = await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Equal(0, result.Closed);
        Assert.Equal(0, result.AlreadyClosed);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task TickAsync_OneExpiredSession_IsClosedAtItsExpectedEndAndTheRoomIsFreed()
    {
        TestWorld world = new();
        List<OccupancySession> sessions = SeedExpired(world, 1);
        AutoCheckoutResult result = await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Equal(1, result.Closed);
        OccupancySession stored = Assert.Single(world.Occupancy.All);
        Assert.Equal(CheckOutType.Auto, stored.CheckOutType);
        Assert.Equal(sessions[0].ExpectedEndTime, stored.CheckOutTime);
        Assert.Equal(RoomStatus.Available, (await world.Rooms.FindByIdAsync(sessions[0].RoomId, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task TickAsync_OnlyExpiredSessionsAreClosed()
    {
        TestWorld world = new();
        world.SeedSession(world.AddHall("LONG"), world.AddInstructor("dr.long"), 120);
        List<OccupancySession> shortOnes = SeedExpired(world, 2, 10);
        AutoCheckoutResult result = await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Equal(2, result.Closed);
        Assert.Equal(1, world.Occupancy.All.Count(session => session.IsActive()));
        Assert.True(shortOnes.All(session => world.Occupancy.All.Single(stored => stored.Id == session.Id).CheckOutType == CheckOutType.Auto));
    }

    [Fact]
    public async Task TickAsync_MoreExpiredSessionsThanOneBatch_DrainsAllOfThemInOneTick()
    {
        TestWorld world = WorldWith(batchSize: 2);
        SeedExpired(world, 7);
        AutoCheckoutResult result = await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Equal(7, result.Closed);
        Assert.Equal(0, world.Occupancy.All.Count(session => session.IsActive()));
    }

    [Fact]
    public async Task TickAsync_AFailingSession_DoesNotStopTheOthersAndIsReported()
    {
        TestWorld world = new();
        List<OccupancySession> sessions = SeedExpired(world, 3);
        world.Occupancy.ThrowOnClose.Add(sessions[1].Id);
        AutoCheckoutResult result = await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Equal(2, result.Closed);
        AutoCheckoutFailure failure = Assert.Single(result.Failures);
        Assert.Equal(sessions[1].Id, failure.SessionId);
        Assert.Contains("Simulated", failure.Error);
    }

    [Fact]
    public async Task TickAsync_EverySessionFailing_TerminatesInsteadOfSpinning()
    {
        TestWorld world = WorldWith(batchSize: 2);
        foreach (OccupancySession session in SeedExpired(world, 4)) world.Occupancy.ThrowOnClose.Add(session.Id);
        AutoCheckoutResult result = await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Equal(0, result.Closed);
        Assert.Equal(2, result.Failures.Count); // the first batch is retried only once, then the tick gives up
    }

    [Fact]
    public async Task TickAsync_RunAgain_FindsNothingLeftToDo()
    {
        TestWorld world = new();
        SeedExpired(world, 3);
        await world.Scheduler.TickAsync(CancellationToken.None);
        AutoCheckoutResult second = await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Equal(0, second.Closed + second.AlreadyClosed + second.Failures.Count);
    }

    [Fact]
    public async Task TickAsync_TwoTicksAtTheSameTime_CloseEachSessionExactlyOnce()
    {
        TestWorld world = new();
        SeedExpired(world, 20);
        AutoCheckoutResult[] results = await Task.WhenAll(world.Scheduler.TickAsync(CancellationToken.None), world.Scheduler.TickAsync(CancellationToken.None));
        Assert.Equal(20, results.Sum(result => result.Closed));
        Assert.Empty(results.SelectMany(result => result.Failures));
        Assert.Equal(20, world.Occupancy.All.Count(session => session.CheckOutType == CheckOutType.Auto));
    }

    [Fact]
    public async Task TickAsync_AfterALongOutage_ClosesEverySessionAtItsOwnExpectedEnd()
    {
        TestWorld world = new();
        List<OccupancySession> sessions = SeedExpired(world, 3, 10);
        world.Clock.Advance(TimeSpan.FromDays(3)); // the process was down; nothing in memory knew about the sessions
        await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.True(sessions.All(session => world.Occupancy.All.Single(stored => stored.Id == session.Id).CheckOutTime == session.ExpectedEndTime));
    }

    // ---- FindExpiredAsync ----
    [Fact]
    public async Task FindExpiredAsync_SessionEndingExactlyNow_IsIncluded()
    {
        TestWorld world = new();
        world.SeedSession(world.AddHall(), world.AddInstructor(), 30);
        Assert.Single(await world.Scheduler.FindExpiredAsync(TestWorld.Start + TimeSpan.FromMinutes(30), CancellationToken.None));
    }

    [Fact]
    public async Task FindExpiredAsync_OneMillisecondBeforeTheEnd_IsExcluded()
    {
        TestWorld world = new();
        world.SeedSession(world.AddHall(), world.AddInstructor(), 30);
        Assert.Empty(await world.Scheduler.FindExpiredAsync(TestWorld.Start + TimeSpan.FromMinutes(30) - TimeSpan.FromMilliseconds(1), CancellationToken.None));
    }

    [Fact]
    public async Task FindExpiredAsync_ReturnsTheOldestFirstAndNoMoreThanTheBatchSize()
    {
        TestWorld world = WorldWith(batchSize: 2);
        world.SeedSession(world.AddHall("H-3"), world.AddInstructor("dr.three"), 30);
        world.SeedSession(world.AddHall("H-1"), world.AddInstructor("dr.one"), 10);
        world.SeedSession(world.AddHall("H-2"), world.AddInstructor("dr.two"), 20);
        IReadOnlyList<OccupancySession> found = await world.Scheduler.FindExpiredAsync(TestWorld.Start + TimeSpan.FromHours(1), CancellationToken.None);
        Assert.Equal([10, 20], found.Select(session => (int)(session.ExpectedEndTime - session.CheckInTime).TotalMinutes).ToArray());
    }

    [Fact]
    public async Task FindExpiredAsync_ClosedSessions_AreNeverReturned()
    {
        TestWorld world = new();
        SeedExpired(world, 2);
        await world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Empty(await world.Scheduler.FindExpiredAsync(world.Clock.GetUtcNow(), CancellationToken.None));
    }

    [Fact] public async Task FindExpiredAsync_NoSessionsAtAll_ReturnsAnEmptyList() => Assert.Empty(await new TestWorld().Scheduler.FindExpiredAsync(DateTimeOffset.MaxValue, CancellationToken.None));
}
