using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

/// <summary>Shared seeding helpers for the occupancy repository tests.</summary>
public abstract class OccupancyTestBase : DatabaseTestBase
{
    protected async Task<OccupancySession> OpenSessionAsync(Room room, Instructor instructor, Device device, DateTimeOffset? checkIn = null, int minutes = 60)
    {
        OccupancySession session = OccupancySession.Start(room.Id, instructor.Id, device.Id, checkIn ?? Samples.Now, minutes);
        await Occupancy.OpenAsync(session, None);
        return session;
    }

    protected async Task<OccupancySession> SeedClosedSessionAsync(Room room, Instructor instructor, Device device, DateTimeOffset checkIn, DateTimeOffset checkOut,
        CheckOutType type = CheckOutType.Manual)
    {
        OccupancySession session = await OpenSessionAsync(room, instructor, device, checkIn, 480);
        session.Close(type, checkOut);
        Assert.True(await Occupancy.CloseAsync(session, None));
        return session;
    }

    protected static async Task<Exception?> CaptureAsync(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception error) { return error; }
    }

    protected async Task<long> CountSessionsAsync(string whereClause = "true")
    {
        await using PgSession session = await Source.OpenSessionAsync();
        return (await session.QueryAsync($"SELECT count(*) AS n FROM occupancy_sessions WHERE {whereClause}")).Rows[0].GetInt64("n");
    }
}

public sealed class PostgresOccupancyRepositoryOpenTests : OccupancyTestBase
{
    [Fact]
    public async Task Open_ValidSession_IsReadableByRoomWithEveryField()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession opened = await OpenSessionAsync(room, instructor, device, Samples.Now, 45);
        OccupancySession loaded = (await Occupancy.FindActiveByRoomAsync(room.Id, None))!;
        Assert.Equal(opened.Id, loaded.Id);
        Assert.Equal(instructor.Id, loaded.InstructorId);
        Assert.Equal(device.Id, loaded.DeviceId);
        Assert.Equal(Samples.Now, loaded.CheckInTime);
        Assert.Equal(Samples.Now.AddMinutes(45), loaded.ExpectedEndTime);
        Assert.Null(loaded.CheckOutTime);
        Assert.Null(loaded.CheckOutType);
    }

    [Fact]
    public async Task Open_MarksTheRoomOccupiedInTheSameTransaction()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await OpenSessionAsync(room, instructor, device);
        Room loaded = (await Rooms.FindByIdAsync(room.Id, None))!;
        Assert.Equal(RoomStatus.Occupied, loaded.Status);
        Assert.Equal(1L, loaded.Version);
    }

    [Fact]
    public async Task Open_MinimumDurationOfOneMinute_IsStored()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession opened = await OpenSessionAsync(room, instructor, device, Samples.Now, OccupancySession.MinimumDurationMinutes);
        Assert.Equal(Samples.Now.AddMinutes(1), (await Occupancy.FindActiveByRoomAsync(room.Id, None))!.ExpectedEndTime);
        Assert.NotNull(opened);
    }

    [Fact]
    public async Task Open_MaximumDurationOfEightHours_IsStored()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await OpenSessionAsync(room, instructor, device, Samples.Now, OccupancySession.MaximumDurationMinutes);
        Assert.Equal(Samples.Now.AddHours(8), (await Occupancy.FindActiveByRoomAsync(room.Id, None))!.ExpectedEndTime);
    }

    [Fact]
    public async Task Open_NonUtcOffset_IsStoredAsTheSameInstant()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        DateTimeOffset cairo = new(2026, 11, 1, 11, 0, 0, TimeSpan.FromHours(2));        // 09:00 UTC
        OccupancySession opened = await OpenSessionAsync(room, instructor, device, cairo, 60);
        OccupancySession loaded = (await Occupancy.FindActiveByRoomAsync(room.Id, None))!;
        Assert.Equal(cairo.UtcDateTime, loaded.CheckInTime.UtcDateTime);
        Assert.Equal(TimeSpan.Zero, loaded.CheckInTime.Offset);
        Assert.NotNull(opened);
    }

    [Fact]
    public async Task Open_RoomFreedByACheckOut_CanBeTakenByAnotherInstructor()
    {
        (Instructor first, Device firstDevice) = await SeedInstructorWithDeviceAsync();
        (Instructor second, Device secondDevice) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await SeedClosedSessionAsync(room, first, firstDevice, Samples.Now, Samples.Now.AddMinutes(30));
        OccupancySession next = await OpenSessionAsync(room, second, secondDevice, Samples.Now.AddMinutes(31));
        Assert.Equal(next.Id, (await Occupancy.FindActiveByRoomAsync(room.Id, None))!.Id);
        Assert.Equal(3L, (await Rooms.FindByIdAsync(room.Id, None))!.Version);
    }

    [Fact]
    public async Task Open_InstructorAfterCheckOut_CanTakeAnotherRoom()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room firstRoom = await SeedRoomAsync();
        Room secondRoom = await SeedRoomAsync();
        await SeedClosedSessionAsync(firstRoom, instructor, device, Samples.Now, Samples.Now.AddMinutes(30));
        await OpenSessionAsync(secondRoom, instructor, device, Samples.Now.AddMinutes(40));
        Assert.Equal(secondRoom.Id, (await Occupancy.FindActiveByInstructorAsync(instructor.Id, None))!.RoomId);
    }

    [Fact]
    public async Task Open_TwoDevicesOfTheSameInstructor_EitherCanBeUsed()
    {
        (Instructor instructor, Device first) = await SeedInstructorWithDeviceAsync();
        Device second = Samples.Device(instructor.Id, status: DeviceStatus.Approved);
        await Devices.AddAsync(second, None);
        Room room = await SeedRoomAsync();
        await OpenSessionAsync(room, instructor, second);
        Assert.Equal(second.Id, (await Occupancy.FindActiveByRoomAsync(room.Id, None))!.DeviceId);
        Assert.NotEqual(first.Id, second.Id);
    }
}

public sealed class PostgresOccupancyRepositoryOpenRejectionTests : OccupancyTestBase
{
    [Fact]
    public async Task Open_RoomAlreadyOccupied_ThrowsRoomNotAvailableAndKeepsTheFirstSession()
    {
        (Instructor first, Device firstDevice) = await SeedInstructorWithDeviceAsync();
        (Instructor second, Device secondDevice) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession winner = await OpenSessionAsync(room, first, firstDevice);
        RoomNotAvailableException error = await Assert.ThrowsAsync<RoomNotAvailableException>(() => OpenSessionAsync(room, second, secondDevice));
        Assert.Contains(room.Id.ToString(), error.Message);
        Assert.Equal(winner.Id, (await Occupancy.FindActiveByRoomAsync(room.Id, None))!.Id);
        Assert.Equal(1L, await CountSessionsAsync());
    }

    [Fact]
    public async Task Open_InstructorAlreadyInAnotherRoom_ThrowsConflictAndLeavesTheSecondRoomAvailable()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room firstRoom = await SeedRoomAsync();
        Room secondRoom = await SeedRoomAsync();
        await OpenSessionAsync(firstRoom, instructor, device);
        await Assert.ThrowsAsync<ConflictException>(() => OpenSessionAsync(secondRoom, instructor, device));
        Assert.Equal(RoomStatus.Available, (await Rooms.FindByIdAsync(secondRoom.Id, None))!.Status);
        Assert.Equal(0L, (await Rooms.FindByIdAsync(secondRoom.Id, None))!.Version);
    }

    [Fact]
    public async Task Open_SameRoomAndSameInstructor_ReportsTheRoomAsUnavailable()
    {
        // Both partial unique indexes are violated; the repository must pick one deterministic, meaningful answer.
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await OpenSessionAsync(room, instructor, device);
        Exception? error = await CaptureAsync(() => OpenSessionAsync(room, instructor, device));
        Assert.True(error is RoomNotAvailableException);
    }

    [Fact]
    public async Task Open_DeviceOfAnotherInstructor_ThrowsInvalidState()
    {
        (Instructor owner, Device ownersDevice) = await SeedInstructorWithDeviceAsync();
        (Instructor thief, _) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await Assert.ThrowsAsync<InvalidStateException>(() => OpenSessionAsync(room, thief, ownersDevice));
        Assert.Equal(0L, await CountSessionsAsync());
        Assert.NotNull(owner);
    }

    [Fact]
    public async Task Open_UnknownDevice_ThrowsInvalidState()
    {
        (Instructor instructor, _) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        Device phantom = Samples.Device(instructor.Id, status: DeviceStatus.Approved);           // never persisted
        await Assert.ThrowsAsync<InvalidStateException>(() => OpenSessionAsync(room, instructor, phantom));
    }

    [Fact]
    public async Task Open_UnknownRoom_ThrowsNotFound()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        OccupancySession session = OccupancySession.Start(Guid.CreateVersion7(), instructor.Id, device.Id, Samples.Now, 30);
        await Assert.ThrowsAsync<NotFoundException>(() => Occupancy.OpenAsync(session, None));
    }

    [Fact]
    public async Task Open_DuplicateSessionIdentifier_ThrowsConflict()
    {
        (Instructor first, Device firstDevice) = await SeedInstructorWithDeviceAsync();
        (Instructor second, Device secondDevice) = await SeedInstructorWithDeviceAsync();
        Room firstRoom = await SeedRoomAsync();
        Room secondRoom = await SeedRoomAsync();
        OccupancySession original = await OpenSessionAsync(firstRoom, first, firstDevice);
        OccupancySession clone = new(original.Id, secondRoom.Id, second.Id, secondDevice.Id, Samples.Now, Samples.Now.AddHours(1), null, null);
        ConflictException error = await Assert.ThrowsAsync<ConflictException>(() => Occupancy.OpenAsync(clone, None));
        Assert.Contains("identifier", error.Message);
    }

    [Fact]
    public async Task Open_AlreadyClosedSession_ThrowsArgumentException()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession closed = OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 30);
        closed.Close(CheckOutType.Manual, Samples.Now.AddMinutes(5));
        await Assert.ThrowsAsync<ArgumentException>(() => Occupancy.OpenAsync(closed, None));
        Assert.Equal(0L, await CountSessionsAsync());
    }

    [Fact] public async Task Open_Null_ThrowsArgumentNull() => await Assert.ThrowsAsync<ArgumentNullException>(() => Occupancy.OpenAsync(null!, None));

    [Fact]
    public async Task Open_CancelledToken_ThrowsOperationCanceledAndStoresNothing()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        OccupancySession session = OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 30);
        Exception? error = await CaptureAsync(() => Occupancy.OpenAsync(session, cancelled.Token));
        Assert.True(error is OperationCanceledException);
        Assert.Equal(0L, await CountSessionsAsync());
    }
}
