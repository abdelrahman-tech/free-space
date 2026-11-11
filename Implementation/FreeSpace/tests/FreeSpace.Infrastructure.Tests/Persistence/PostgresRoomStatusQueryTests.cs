using FreeSpace.Application.Abstractions;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public sealed class PostgresRoomStatusQueryTests : OccupancyTestBase
{
    [Fact] public async Task List_NoRooms_ReturnsEmpty() => Assert.Empty(await StatusQuery.ListAsync(None));

    [Fact]
    public async Task List_AvailableRoom_HasNoOccupant()
    {
        Room room = await SeedRoomAsync(Samples.Hall(code: "H-AVAIL", building: "Science", floor: 3, capacity: 120));
        RoomStatusView view = (await StatusQuery.ListAsync(None)).Single();
        Assert.Equal(room.Id, view.RoomId);
        Assert.Equal("H-AVAIL", view.Code);
        Assert.Equal("Science", view.Building);
        Assert.Equal(3, view.Floor);
        Assert.Equal(120, view.Capacity);
        Assert.Equal(RoomType.LectureHall, view.RoomType);
        Assert.Equal(RoomStatus.Available, view.Status);
        Assert.Null(view.OccupiedByName);
        Assert.Null(view.OccupiedByTitle);
        Assert.Null(view.CheckInTime);
        Assert.Null(view.ExpectedEndTime);
    }

    [Fact]
    public async Task List_OccupiedRoom_ShowsWhoHasItAndUntilWhen()
    {
        Instructor instructor = Samples.Instructor(fullName: "Dr. Mona Hassan", title: InstructorTitle.Doctor);
        await Users.AddAsync(instructor, None);
        Device device = Samples.Device(instructor.Id, status: DeviceStatus.Approved);
        await Devices.AddAsync(device, None);
        Room room = await SeedRoomAsync(Samples.Lab(code: "L-BUSY"));
        await OpenSessionAsync(room, instructor, device, Samples.Now, 90);
        RoomStatusView view = (await StatusQuery.ListAsync(None)).Single();
        Assert.Equal(RoomStatus.Occupied, view.Status);
        Assert.Equal(RoomType.Lab, view.RoomType);
        Assert.Equal("Dr. Mona Hassan", view.OccupiedByName);
        Assert.Equal(InstructorTitle.Doctor, view.OccupiedByTitle);
        Assert.Equal(Samples.Now, view.CheckInTime);
        Assert.Equal(Samples.Now.AddMinutes(90), view.ExpectedEndTime);
    }

    [Fact]
    public async Task List_TeachingAssistantTitle_IsMappedFromItsScreamingSnakeLabel()
    {
        Instructor assistant = Samples.Instructor(title: InstructorTitle.TeachingAssistant, fullName: "Eng. Omar Said");
        await Users.AddAsync(assistant, None);
        Device device = Samples.Device(assistant.Id, status: DeviceStatus.Approved);
        await Devices.AddAsync(device, None);
        await OpenSessionAsync(await SeedRoomAsync(), assistant, device);
        Assert.Equal(InstructorTitle.TeachingAssistant, (await StatusQuery.ListAsync(None)).Single().OccupiedByTitle);
    }

    [Fact]
    public async Task List_AfterCheckOut_TheRoomIsAvailableAgainWithNoOccupant()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        await SeedClosedSessionAsync(room, instructor, device, Samples.Now, Samples.Now.AddMinutes(30));
        RoomStatusView view = (await StatusQuery.ListAsync(None)).Single();
        Assert.Equal(RoomStatus.Available, view.Status);
        Assert.Null(view.OccupiedByName);
        Assert.Null(view.CheckInTime);
    }

    [Fact]
    public async Task List_IsOrderedByBuildingFloorThenCaseInsensitiveCode()
    {
        await SeedRoomAsync(Samples.Hall(code: "b2", building: "North", floor: 2));
        await SeedRoomAsync(Samples.Hall(code: "Z9", building: "East", floor: 5));
        await SeedRoomAsync(Samples.Hall(code: "C1", building: "North", floor: 1));
        await SeedRoomAsync(Samples.Hall(code: "a1", building: "North", floor: 1));
        Assert.Equal(new[] { "Z9", "a1", "C1", "b2" }, (await StatusQuery.ListAsync(None)).Select(view => view.Code).ToArray());
    }

    [Fact]
    public async Task List_MixesOccupiedAndAvailableRoomsOfBothTypes()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room busy = await SeedRoomAsync(Samples.Hall(code: "A-BUSY"));
        await SeedRoomAsync(Samples.Lab(code: "B-FREE"));
        await OpenSessionAsync(busy, instructor, device);
        IReadOnlyList<RoomStatusView> views = await StatusQuery.ListAsync(None);
        Assert.Equal(2, views.Count);
        Assert.Equal(RoomStatus.Occupied, views.Single(view => view.Code == "A-BUSY").Status);
        Assert.Equal(RoomStatus.Available, views.Single(view => view.Code == "B-FREE").Status);
    }

    [Fact]
    public async Task List_ReportsEachOccupantAgainstTheirOwnRoom()
    {
        for (int index = 0; index < 3; index++)
        {
            Instructor instructor = Samples.Instructor(fullName: $"Instructor {index}");
            await Users.AddAsync(instructor, None);
            Device device = Samples.Device(instructor.Id, status: DeviceStatus.Approved);
            await Devices.AddAsync(device, None);
            await OpenSessionAsync(await SeedRoomAsync(Samples.Hall(code: $"R{index}")), instructor, device);
        }
        IReadOnlyList<RoomStatusView> views = await StatusQuery.ListAsync(None);
        Assert.Equal(new[] { "Instructor 0", "Instructor 1", "Instructor 2" }, views.Select(view => view.OccupiedByName!).ToArray());
    }

    [Fact]
    public async Task List_ReturnsOneRowPerRoomEvenWithManyClosedSessions()
    {
        (Instructor instructor, Device device) = await SeedInstructorWithDeviceAsync();
        Room room = await SeedRoomAsync();
        for (int hour = 0; hour < 4; hour++)
            await SeedClosedSessionAsync(room, instructor, device, Samples.Now.AddHours(hour), Samples.Now.AddHours(hour).AddMinutes(20));
        Assert.Equal(1, (await StatusQuery.ListAsync(None)).Count);
    }
}
