using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Persistence;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

/// <summary>Real concurrency against the real database: the unique indexes and the status trigger, not C# locks, must arbitrate.</summary>
public sealed class PostgresOccupancyRepositoryRaceTests : OccupancyTestBase
{
    private const int Contenders = 8;

    private static async Task<Exception?> TryOpenAsync(PostgresOccupancyRepository repository, OccupancySession session, Task startSignal)
    {
        await startSignal;
        try { await repository.OpenAsync(session, CancellationToken.None); return null; }
        catch (Exception error) { return error; }
    }

    [Fact]
    public async Task Race_EightInstructorsOneRoom_ExactlyOneWins()
    {
        Room room = await SeedRoomAsync();
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Task<Exception?>> attempts = [];
        for (int index = 0; index < Contenders; index++)
        {
            (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
            attempts.Add(TryOpenAsync(Occupancy, OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 60), start.Task));
        }
        start.SetResult();
        Exception?[] outcomes = await Task.WhenAll(attempts);
        Assert.Equal(1, outcomes.Count(outcome => outcome is null));
        Assert.Equal(Contenders - 1, outcomes.Count(outcome => outcome is RoomNotAvailableException));
        Assert.Equal(1L, await CountSessionsAsync("check_out_time IS NULL"));
        Assert.Equal(1L, (await Rooms.FindByIdAsync(room.Id, None))!.Version);
    }

    [Fact]
    public async Task Race_OneInstructorEightRooms_ExactlyOneWins()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Room> rooms = [];
        List<Task<Exception?>> attempts = [];
        for (int index = 0; index < Contenders; index++)
        {
            Room room = await SeedRoomAsync();
            rooms.Add(room);
            attempts.Add(TryOpenAsync(Occupancy, OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 60), start.Task));
        }
        start.SetResult();
        Exception?[] outcomes = await Task.WhenAll(attempts);
        Assert.Equal(1, outcomes.Count(outcome => outcome is null));
        Assert.Equal(Contenders - 1, outcomes.Count(outcome => outcome is ConflictException));
        IReadOnlyList<Room> after = await Rooms.ListAsync(None);
        Assert.Equal(1, after.Count(room => room.Status == RoomStatus.Occupied));       // the losers' rooms were not marked occupied
    }

    [Fact]
    public async Task Race_TenConcurrentClosersOfOneSession_ExactlyOneReturnsTrue()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        OccupancySession session = await OpenSessionAsync(room, instructor, device);
        session.Close(CheckOutType.Manual, Samples.Now.AddMinutes(15));
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Task<bool>> closers = Enumerable.Range(0, 10).Select(async _ =>
        {
            await start.Task;
            return await Occupancy.CloseAsync(session, CancellationToken.None);
        }).ToList();
        start.SetResult();
        bool[] results = await Task.WhenAll(closers);
        Assert.Equal(1, results.Count(result => result));
        Assert.Equal(2L, (await Rooms.FindByIdAsync(room.Id, None))!.Version);            // freed exactly once
    }

    [Fact]
    public async Task Race_EightIndependentRoomsAndInstructors_AllSucceed()
    {
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Task<Exception?>> attempts = [];
        for (int index = 0; index < Contenders; index++)
        {
            (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
            Room room = await SeedRoomAsync();
            attempts.Add(TryOpenAsync(Occupancy, OccupancySession.Start(room.Id, instructor.Id, device.Id, Samples.Now, 60), start.Task));
        }
        start.SetResult();
        Assert.All(await Task.WhenAll(attempts), outcome => Assert.Null(outcome));
        Assert.Equal((long)Contenders, await CountSessionsAsync("check_out_time IS NULL"));
    }

    [Fact]
    public async Task Race_RepeatedContentionOnOneRoom_NeverLeavesTwoActiveSessionsAndEndsConsistent()
    {
        Room room = await SeedRoomAsync();
        List<(Instructor Instructor, Device Device)> people = [];
        for (int index = 0; index < 4; index++) people.Add(await SeedInstructorWithDeviceAsync());
        int successfulOpens = 0;
        await Task.WhenAll(people.Select(async person =>
        {
            for (int round = 0; round < 12; round++)
            {
                OccupancySession session = OccupancySession.Start(room.Id, person.Instructor.Id, person.Device.Id, Samples.Now, 30);
                try { await Occupancy.OpenAsync(session, CancellationToken.None); }
                catch (RoomNotAvailableException) { await Task.Yield(); continue; }
                Interlocked.Increment(ref successfulOpens);
                session.Close(CheckOutType.Manual, Samples.Now.AddMinutes(1));
                Assert.True(await Occupancy.CloseAsync(session, CancellationToken.None));
            }
        }));
        Room final = (await Rooms.FindByIdAsync(room.Id, None))!;
        Assert.Equal(RoomStatus.Available, final.Status);
        Assert.Equal(2L * successfulOpens, final.Version);
        Assert.Equal(0L, await CountSessionsAsync("check_out_time IS NULL"));
        Assert.Equal((long)successfulOpens, await CountSessionsAsync());
        Assert.True(successfulOpens >= 1);
    }
}
