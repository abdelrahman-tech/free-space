using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public sealed class PostgresOccupancyRepositoryCloseTests : OccupancyTestBase
{
    [Fact]
    public async Task Close_ActiveSession_PersistsTheCheckOutAndReturnsTrue()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = await OpenSessionAsync(room, instructor, device);
        session.Close(CheckOutType.Manual, Samples.Now.AddMinutes(25));
        Assert.True(await Occupancy.CloseAsync(session, None));
        OccupancySession stored = (await Occupancy.ListClosedOverlappingAsync(Samples.Now.AddDays(-1), Samples.Now.AddDays(1), None)).Single();
        Assert.Equal(session.Id, stored.Id);
        Assert.Equal(Samples.Now.AddMinutes(25), stored.CheckOutTime);
        Assert.Equal(CheckOutType.Manual, stored.CheckOutType);
    }

    [Fact]
    public async Task Close_FreesTheRoomAndAdvancesItsVersion()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = await OpenSessionAsync(room, instructor, device);
        session.Close(CheckOutType.Manual, Samples.Now.AddMinutes(1));
        await Occupancy.CloseAsync(session, None);
        Room loaded = (await Rooms.FindByIdAsync(room.Id, None))!;
        Assert.Equal(RoomStatus.Available, loaded.Status);
        Assert.Equal(2L, loaded.Version);
        Assert.Null(await Occupancy.FindActiveByRoomAsync(room.Id, None));
    }

    [Fact]
    public async Task Close_SecondCall_ReturnsFalseAndKeepsTheFirstCheckOut()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = await OpenSessionAsync(room, instructor, device);
        session.Close(CheckOutType.Manual, Samples.Now.AddMinutes(10));
        Assert.True(await Occupancy.CloseAsync(session, None));
        OccupancySession late = new(session.Id, room.Id, instructor.Id, device.Id, Samples.Now, Samples.Now.AddHours(1), Samples.Now.AddMinutes(50), CheckOutType.Auto);
        Assert.False(await Occupancy.CloseAsync(late, None));
        OccupancySession stored = (await Occupancy.ListClosedOverlappingAsync(Samples.Now.AddDays(-1), Samples.Now.AddDays(1), None)).Single();
        Assert.Equal(Samples.Now.AddMinutes(10), stored.CheckOutTime);
        Assert.Equal(CheckOutType.Manual, stored.CheckOutType);
        Assert.Equal(2L, (await Rooms.FindByIdAsync(room.Id, None))!.Version);          // the failed second close did not touch the room
    }

    [Fact]
    public async Task Close_AutomaticCheckOut_RoundTripsItsType()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = await OpenSessionAsync(room, instructor, device, Samples.Now, 30);
        session.Close(CheckOutType.Auto, session.ExpectedEndTime);
        await Occupancy.CloseAsync(session, None);
        Assert.Equal(CheckOutType.Auto, (await Occupancy.ListClosedOverlappingAsync(Samples.Now.AddDays(-1), Samples.Now.AddDays(1), None)).Single().CheckOutType);
    }

    [Fact]
    public async Task Close_UnknownSession_ReturnsFalse()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession ghost = OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 30);
        ghost.Close(CheckOutType.Manual, Samples.Now.AddMinutes(1));
        Assert.False(await Occupancy.CloseAsync(ghost, None));
    }

    [Fact]
    public async Task Close_ZeroLengthSession_IsAllowed()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = await OpenSessionAsync(room, instructor, device);
        session.Close(CheckOutType.Manual, session.CheckInTime);
        Assert.True(await Occupancy.CloseAsync(session, None));
    }

    [Fact]
    public async Task Close_CheckOutBeforeTheStoredCheckIn_ThrowsDomainValidationAndLeavesTheSessionActive()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession stored = await OpenSessionAsync(room, instructor, device, Samples.Now);
        // A stale in-memory copy with an earlier check-in passes the domain rule but contradicts the stored row.
        OccupancySession stale = new(stored.Id, room.Id, instructor.Id, device.Id, Samples.Now.AddHours(-3), Samples.Now.AddHours(1),
            Samples.Now.AddHours(-2), CheckOutType.Manual);
        await Assert.ThrowsAsync<DomainValidationException>(() => Occupancy.CloseAsync(stale, None));
        Assert.NotNull(await Occupancy.FindActiveByRoomAsync(room.Id, None));
        Assert.Equal(RoomStatus.Occupied, (await Rooms.FindByIdAsync(room.Id, None))!.Status);
    }

    [Fact]
    public async Task Close_OneSession_LeavesOtherActiveSessionsAndRoomsUntouched()
    {
        (Instructor first, Device firstDevice) = await SeedInstructorWithDeviceAsync();
        (Instructor second, Device secondDevice) = await SeedInstructorWithDeviceAsync();
        Room firstRoom = await SeedRoomAsync();
        Room secondRoom = await SeedRoomAsync();
        OccupancySession closing = await OpenSessionAsync(firstRoom, first, firstDevice);
        OccupancySession staying = await OpenSessionAsync(secondRoom, second, secondDevice);
        closing.Close(CheckOutType.Manual, Samples.Now.AddMinutes(5));
        await Occupancy.CloseAsync(closing, None);
        Assert.Equal(staying.Id, (await Occupancy.FindActiveByRoomAsync(secondRoom.Id, None))!.Id);
        Assert.Equal(RoomStatus.Occupied, (await Rooms.FindByIdAsync(secondRoom.Id, None))!.Status);
    }

    [Fact]
    public async Task Close_StillActiveSession_ThrowsArgumentException()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession active = await OpenSessionAsync(room, instructor, device);
        await Assert.ThrowsAsync<ArgumentException>(() => Occupancy.CloseAsync(active, None));
    }

    [Fact] public async Task Close_Null_ThrowsArgumentNull() => await Assert.ThrowsAsync<ArgumentNullException>(() => Occupancy.CloseAsync(null!, None));
}

public sealed class PostgresOccupancyRepositoryFindActiveByInstructorTests : OccupancyTestBase
{
    [Fact]
    public async Task FindActiveByInstructor_CheckedIn_ReturnsTheSession()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession opened = await OpenSessionAsync(room, instructor, device);
        OccupancySession found = (await Occupancy.FindActiveByInstructorAsync(instructor.Id, None))!;
        Assert.Equal(opened.Id, found.Id);
        Assert.Equal(room.Id, found.RoomId);
    }

    [Fact]
    public async Task FindActiveByInstructor_NeverCheckedIn_ReturnsNull()
    {
        (Instructor instructor, _) = await SeedInstructorWithDeviceAsync();
        Assert.Null(await Occupancy.FindActiveByInstructorAsync(instructor.Id, None));
    }

    [Fact]
    public async Task FindActiveByInstructor_AfterCheckOut_ReturnsNull()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await SeedClosedSessionAsync(room, instructor, device, Samples.Now, Samples.Now.AddMinutes(20));
        Assert.Null(await Occupancy.FindActiveByInstructorAsync(instructor.Id, None));
    }

    [Fact]
    public async Task FindActiveByInstructor_OtherInstructorsSession_IsNotReturned()
    {
        (Instructor busy, Device busyDevice) = await SeedInstructorWithDeviceAsync();
        (Instructor idle, _) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await OpenSessionAsync(room, busy, busyDevice);
        Assert.Null(await Occupancy.FindActiveByInstructorAsync(idle.Id, None));
    }

    [Fact] public async Task FindActiveByInstructor_EmptyGuid_ReturnsNull() => Assert.Null(await Occupancy.FindActiveByInstructorAsync(Guid.Empty, None));
    [Fact] public async Task FindActiveByInstructor_UnknownInstructor_ReturnsNull() => Assert.Null(await Occupancy.FindActiveByInstructorAsync(Guid.CreateVersion7(), None));

    [Fact]
    public async Task FindActiveByInstructor_WithHistory_ReturnsOnlyTheCurrentSession()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room firstRoom = await SeedRoomAsync();
        Room secondRoom = await SeedRoomAsync();
        await SeedClosedSessionAsync(firstRoom, instructor, device, Samples.Now, Samples.Now.AddMinutes(20));
        OccupancySession current = await OpenSessionAsync(secondRoom, instructor, device, Samples.Now.AddHours(1));
        Assert.Equal(current.Id, (await Occupancy.FindActiveByInstructorAsync(instructor.Id, None))!.Id);
    }
}

public sealed class PostgresOccupancyRepositoryFindActiveByRoomTests : OccupancyTestBase
{
    [Fact]
    public async Task FindActiveByRoom_Occupied_ReturnsTheSession()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession opened = await OpenSessionAsync(room, instructor, device);
        Assert.Equal(opened.Id, (await Occupancy.FindActiveByRoomAsync(room.Id, None))!.Id);
    }

    [Fact]
    public async Task FindActiveByRoom_EmptyRoom_ReturnsNull()
    {
        Room room = await SeedRoomAsync();
        Assert.Null(await Occupancy.FindActiveByRoomAsync(room.Id, None));
    }

    [Fact]
    public async Task FindActiveByRoom_AfterCheckOut_ReturnsNull()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await SeedClosedSessionAsync(room, instructor, device, Samples.Now, Samples.Now.AddMinutes(20));
        Assert.Null(await Occupancy.FindActiveByRoomAsync(room.Id, None));
    }

    [Fact]
    public async Task FindActiveByRoom_OtherRoomsSession_IsNotReturned()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room busy = await SeedRoomAsync();
        Room quiet = await SeedRoomAsync();
        await OpenSessionAsync(busy, instructor, device);
        Assert.Null(await Occupancy.FindActiveByRoomAsync(quiet.Id, None));
    }

    [Fact] public async Task FindActiveByRoom_EmptyGuid_ReturnsNull() => Assert.Null(await Occupancy.FindActiveByRoomAsync(Guid.Empty, None));
    [Fact] public async Task FindActiveByRoom_UnknownRoom_ReturnsNull() => Assert.Null(await Occupancy.FindActiveByRoomAsync(Guid.CreateVersion7(), None));

    [Fact]
    public async Task FindActiveByRoom_ManyPastSessions_ReturnsOnlyTheOpenOne()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        for (int hour = 0; hour < 5; hour++)
            await SeedClosedSessionAsync(room, instructor, device, Samples.Now.AddHours(hour), Samples.Now.AddHours(hour).AddMinutes(30));
        OccupancySession current = await OpenSessionAsync(room, instructor, device, Samples.Now.AddHours(6));
        Assert.Equal(current.Id, (await Occupancy.FindActiveByRoomAsync(room.Id, None))!.Id);
    }
}

public sealed class PostgresOccupancyRepositoryFindExpiredActiveTests : OccupancyTestBase
{
    [Fact]
    public async Task FindExpiredActive_ExactlyAtTheExpectedEnd_IsExpired()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = await OpenSessionAsync(room, instructor, device, Samples.Now, 30);
        Assert.Equal(session.Id, (await Occupancy.FindExpiredActiveAsync(session.ExpectedEndTime, 10, None)).Single().Id);
    }

    [Fact]
    public async Task FindExpiredActive_OneMicrosecondBeforeTheEnd_IsNotExpired()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = await OpenSessionAsync(room, instructor, device, Samples.Now, 30);
        Assert.Empty(await Occupancy.FindExpiredActiveAsync(session.ExpectedEndTime.AddTicks(-10), 10, None));
    }

    [Fact]
    public async Task FindExpiredActive_ClosedSessionsAreNeverReturned()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await SeedClosedSessionAsync(room, instructor, device, Samples.Now.AddHours(-10), Samples.Now.AddHours(-9));
        Assert.Empty(await Occupancy.FindExpiredActiveAsync(Samples.Now.AddDays(7), 10, None));
    }

    [Fact]
    public async Task FindExpiredActive_IsOrderedByExpectedEndOldestFirst()
    {
        List<Guid> expectedOrder = [];
        // Open in a scrambled order so that insertion order cannot explain a passing result.
        foreach (int minutes in new[] { 50, 10, 40, 20, 30 })
        {
            (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
            Room room = await SeedRoomAsync();
            await OpenSessionAsync(room, instructor, device, Samples.Now, minutes);
        }
        IReadOnlyList<OccupancySession> expired = await Occupancy.FindExpiredActiveAsync(Samples.Now.AddHours(2), 10, None);
        Assert.Equal(new[] { 10, 20, 30, 40, 50 }, expired.Select(session => (int)(session.ExpectedEndTime - Samples.Now).TotalMinutes).ToArray());
        Assert.Empty(expectedOrder);
    }

    [Fact]
    public async Task FindExpiredActive_LimitCapsTheBatchAndKeepsTheOldest()
    {
        foreach (int minutes in new[] { 5, 15, 25, 35 })
        {
            (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
            await OpenSessionAsync(await SeedRoomAsync(), instructor, device, Samples.Now, minutes);
        }
        IReadOnlyList<OccupancySession> batch = await Occupancy.FindExpiredActiveAsync(Samples.Now.AddHours(1), 2, None);
        Assert.Equal(new[] { 5, 15 }, batch.Select(session => (int)(session.ExpectedEndTime - Samples.Now).TotalMinutes).ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public async Task FindExpiredActive_NonPositiveLimit_ReturnsNothing(int limit)
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        await OpenSessionAsync(await SeedRoomAsync(), instructor, device, Samples.Now, 5);
        Assert.Empty(await Occupancy.FindExpiredActiveAsync(Samples.Now.AddHours(1), limit, None));
    }

    [Fact]
    public async Task FindExpiredActive_NothingOpen_ReturnsAnEmptyList() => Assert.Empty(await Occupancy.FindExpiredActiveAsync(Samples.Now, 10, None));

    [Fact]
    public async Task FindExpiredActive_MixedExpiredAndRunning_ReturnsOnlyTheExpired()
    {
        (Instructor shortInstructor, Device shortDevice) = await SeedInstructorWithDeviceAsync();
        (Instructor longInstructor, Device longDevice) = await SeedInstructorWithDeviceAsync();
        OccupancySession expired = await OpenSessionAsync(await SeedRoomAsync(), shortInstructor, shortDevice, Samples.Now, 10);
        await OpenSessionAsync(await SeedRoomAsync(), longInstructor, longDevice, Samples.Now, 120);
        Assert.Equal(expired.Id, (await Occupancy.FindExpiredActiveAsync(Samples.Now.AddMinutes(30), 10, None)).Single().Id);
    }
}

public sealed class PostgresOccupancyRepositoryListClosedOverlappingTests : OccupancyTestBase
{
    private static readonly DateTimeOffset From = Samples.Now;                       // 09:00
    private static readonly DateTimeOffset To = Samples.Now.AddHours(2);              // 11:00

    private async Task<IReadOnlyList<Guid>> ListIdsAsync()
        => (await Occupancy.ListClosedOverlappingAsync(From, To, None)).Select(session => session.Id).ToList();

    private async Task<Guid> SeedAsync(DateTimeOffset checkIn, DateTimeOffset checkOut)
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        return (await SeedClosedSessionAsync(await SeedRoomAsync(), instructor, device, checkIn, checkOut)).Id;
    }

    [Fact]
    public async Task ListClosedOverlapping_SessionInsideTheRange_IsIncluded()
        => Assert.Equal(new[] { await SeedAsync(From.AddMinutes(10), From.AddMinutes(50)) }, await ListIdsAsync());

    [Fact]
    public async Task ListClosedOverlapping_SessionCoveringTheWholeRange_IsIncluded()
        => Assert.Equal(new[] { await SeedAsync(From.AddHours(-3), To.AddHours(3)) }, await ListIdsAsync());

    [Fact]
    public async Task ListClosedOverlapping_SessionEndingExactlyAtFrom_IsExcluded()
    {
        await SeedAsync(From.AddHours(-1), From);
        Assert.Empty(await ListIdsAsync());
    }

    [Fact]
    public async Task ListClosedOverlapping_SessionEndingOneMicrosecondAfterFrom_IsIncluded()
        => Assert.Equal(new[] { await SeedAsync(From.AddHours(-1), From.AddTicks(10)) }, await ListIdsAsync());

    [Fact]
    public async Task ListClosedOverlapping_SessionStartingExactlyAtTo_IsExcluded()
    {
        await SeedAsync(To, To.AddHours(1));
        Assert.Empty(await ListIdsAsync());
    }

    [Fact]
    public async Task ListClosedOverlapping_SessionStartingOneMicrosecondBeforeTo_IsIncluded()
        => Assert.Equal(new[] { await SeedAsync(To.AddTicks(-10), To.AddHours(1)) }, await ListIdsAsync());

    [Fact]
    public async Task ListClosedOverlapping_ActiveSessions_AreNeverListed()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        await OpenSessionAsync(await SeedRoomAsync(), instructor, device, From.AddMinutes(5));
        Assert.Empty(await ListIdsAsync());
    }

    [Fact]
    public async Task ListClosedOverlapping_IsOrderedByCheckInTime()
    {
        Guid late = await SeedAsync(From.AddMinutes(90), From.AddMinutes(100));
        Guid early = await SeedAsync(From.AddMinutes(10), From.AddMinutes(20));
        Guid middle = await SeedAsync(From.AddMinutes(50), From.AddMinutes(60));
        Assert.Equal(new[] { early, middle, late }, await ListIdsAsync());
    }

    [Fact]
    public async Task ListClosedOverlapping_ZeroWidthRange_ListsSessionsStrictlyContainingTheInstant()
    {
        Guid containing = await SeedAsync(From.AddMinutes(-5), From.AddMinutes(5));
        await SeedAsync(From.AddMinutes(-10), From);                                   // ends exactly at the instant: excluded
        IReadOnlyList<OccupancySession> found = await Occupancy.ListClosedOverlappingAsync(From, From, None);
        Assert.Equal(new[] { containing }, found.Select(session => session.Id).ToArray());
    }

    [Fact]
    public async Task ListClosedOverlapping_SessionsFarOutsideTheRange_AreIgnored()
    {
        await SeedAsync(From.AddDays(-30), From.AddDays(-30).AddHours(1));
        await SeedAsync(To.AddDays(30), To.AddDays(30).AddHours(1));
        Assert.Empty(await ListIdsAsync());
    }
}
