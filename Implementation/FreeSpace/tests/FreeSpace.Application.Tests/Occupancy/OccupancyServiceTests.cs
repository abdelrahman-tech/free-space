using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Application.Occupancy;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Occupancy;

public sealed class OccupancyServiceCheckInTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task CheckInAsync_ValidScan_OccupiesTheRoomForItsDefaultDurationAndAnnouncesIt()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall(defaultMinutes: 90);
        EventProbe probe = _world.ProbeEvents();

        OccupancySession session = await _world.CheckInAsync(phone, hall);

        Assert.Equal(hall.Id, session.RoomId);
        Assert.Equal(phone.Owner.Id, session.InstructorId);
        Assert.Equal(phone.Device.Id, session.DeviceId);
        Assert.Equal(TestWorld.Start, session.CheckInTime);
        Assert.Equal(TestWorld.Start + TimeSpan.FromMinutes(90), session.ExpectedEndTime);
        Assert.True(session.IsActive());
        Assert.Equal(RoomStatus.Occupied, (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.Status);
        RoomStatusChanged change = Assert.Single(await probe.StopAndReadAsync());
        Assert.Equal(RoomStatus.Occupied, change.Status);
        Assert.Equal(hall.Code, change.RoomCode);
    }

    [Fact]
    public async Task CheckInAsync_Administrator_IsForbidden()
        => await Assert.ThrowsAsync<ForbiddenException>(() => _world.OccupancyService.CheckInAsync(_world.AdminActor, "token", Guid.CreateVersion7(), Guid.CreateVersion7(), new byte[64], CancellationToken.None));

    [Fact]
    public async Task CheckInAsync_InstructorWithoutTheCheckInPermission_IsForbiddenBeforeTheChallengeIsTouched()
    {
        Phone phone = _world.AddPhone("dr.viewer", true, PermissionCodes.ViewRooms);
        await Assert.ThrowsAsync<ForbiddenException>(() => _world.OccupancyService.CheckInAsync(phone.Actor, "token", phone.Device.Id, Guid.CreateVersion7(), new byte[64], CancellationToken.None));
        Assert.Equal(0, _world.Occupancy.OpenCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CheckInAsync_BlankQrToken_IsRejectedWithAValidationError(string? token)
    {
        Phone phone = _world.AddPhone();
        Assert.Equal("qrToken", await TestData.ValidationParameterAsync(() => _world.OccupancyService.CheckInAsync(phone.Actor, token, phone.Device.Id, Guid.CreateVersion7(), new byte[64], CancellationToken.None)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(new byte[0])]
    public async Task CheckInAsync_MissingSignature_IsRejectedWithAValidationError(byte[]? signature)
    {
        Phone phone = _world.AddPhone();
        Assert.Equal("signature", await TestData.ValidationParameterAsync(() => _world.OccupancyService.CheckInAsync(phone.Actor, "token", phone.Device.Id, Guid.CreateVersion7(), signature, CancellationToken.None)));
    }

    [Fact]
    public async Task CheckInAsync_TokenWithSurroundingWhitespace_IsTrimmedBeforeVerification()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        string token = hall.QrCode!.Token;
        (Guid challengeId, byte[] signature) = await _world.SignScanAsync(phone, token);
        OccupancySession session = await _world.OccupancyService.CheckInAsync(phone.Actor, "  " + token + "\n", phone.Device.Id, challengeId, signature, CancellationToken.None);
        Assert.Equal(hall.Id, session.RoomId);
    }
}

public sealed class OccupancyServiceCheckInSequenceTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task CheckInAsync_Lab_UsesTheLabsOwnDefaultDuration()
    {
        Phone phone = _world.AddPhone();
        Lab lab = _world.AddLab();
        OccupancySession session = await _world.CheckInAsync(phone, lab);
        Assert.Equal(TimeSpan.FromMinutes(60), session.ExpectedEndTime - session.CheckInTime);
    }

    [Fact]
    public async Task CheckInAsync_AfterCheckOut_TheInstructorCanCheckIntoAnotherRoom()
    {
        Phone phone = _world.AddPhone();
        LectureHall first = _world.AddHall("A-101");
        LectureHall second = _world.AddHall("A-102");
        await _world.CheckInAsync(phone, first);
        await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);
        OccupancySession next = await _world.CheckInAsync(phone, second);
        Assert.Equal(second.Id, next.RoomId);
    }

    [Fact]
    public async Task CheckInAsync_SecondCheckInUsesItsOwnClock_NotTheFirstOnes()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall(defaultMinutes: 60);
        await _world.CheckInAsync(phone, hall);
        await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);
        _world.Clock.Advance(TimeSpan.FromHours(3));
        OccupancySession again = await _world.CheckInAsync(phone, hall);
        Assert.Equal(TestWorld.Start + TimeSpan.FromHours(4), again.ExpectedEndTime);
    }

    [Fact]
    public async Task CheckInAsync_AfterTheTimerFreedTheRoom_TheNextInstructorCanClaimIt()
    {
        Phone first = _world.AddPhone("dr.first");
        Phone second = _world.AddPhone("dr.second");
        LectureHall hall = _world.AddHall(defaultMinutes: 30);
        await _world.CheckInAsync(first, hall);
        _world.Clock.Advance(TimeSpan.FromMinutes(31));
        await _world.Scheduler.TickAsync(CancellationToken.None);
        Assert.Equal(second.Owner.Id, (await _world.CheckInAsync(second, hall)).InstructorId);
    }

    [Fact]
    public async Task CheckInAsync_ThenCheckOutThenCheckIn_AnnouncesOccupiedAvailableOccupiedInOrder()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        EventProbe probe = _world.ProbeEvents();
        await _world.CheckInAsync(phone, hall);
        await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);
        await _world.CheckInAsync(phone, hall);
        Assert.Equal([RoomStatus.Occupied, RoomStatus.Available, RoomStatus.Occupied], (await probe.StopAndReadAsync()).Select(change => change.Status).ToArray());
    }
}

public sealed class OccupancyServiceCheckInVerificationTests
{
    private readonly TestWorld _world = new();

    private async Task<Exception> FailedCheckInAsync<TException>(Phone phone, string token, byte[]? signatureOverride = null, Guid? challengeOverride = null) where TException : Exception
    {
        (Guid challengeId, byte[] signature) = await _world.SignScanAsync(phone, token);
        return await Assert.ThrowsAsync<TException>(() => _world.OccupancyService.CheckInAsync(phone.Actor, token, phone.Device.Id, challengeOverride ?? challengeId, signatureOverride ?? signature, CancellationToken.None));
    }

    [Fact]
    public async Task CheckInAsync_BadSignature_IsForbiddenAndNothingChanges()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        await FailedCheckInAsync<ForbiddenException>(phone, hall.QrCode!.Token, new byte[64]);
        Assert.Equal(0, _world.Occupancy.OpenCount);
        Assert.Equal(RoomStatus.Available, (await _world.Rooms.FindByIdAsync(hall.Id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task CheckInAsync_ReplayedScan_IsForbidden()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall();
        string token = hall.QrCode!.Token;
        (Guid challengeId, byte[] signature) = await _world.SignScanAsync(phone, token);
        await _world.OccupancyService.CheckInAsync(phone.Actor, token, phone.Device.Id, challengeId, signature, CancellationToken.None);
        await _world.OccupancyService.CheckOutAsync(phone.Actor, CancellationToken.None);
        await Assert.ThrowsAsync<ForbiddenException>(() => _world.OccupancyService.CheckInAsync(phone.Actor, token, phone.Device.Id, challengeId, signature, CancellationToken.None));
    }

    [Fact]
    public async Task CheckInAsync_DeviceStillPending_IsForbidden()
    {
        Phone phone = _world.AddPhone(approved: false);
        LectureHall hall = _world.AddHall();
        ScanChallenge challenge = ScanChallenge.Issue(phone.Device.Id, _world.Clock.GetUtcNow());
        await _world.Challenges.AddAsync(challenge, CancellationToken.None);
        await Assert.ThrowsAsync<ForbiddenException>(() => _world.OccupancyService.CheckInAsync(phone.Actor, hall.QrCode!.Token, phone.Device.Id, challenge.Id, TestWorld.Sign(phone, challenge, hall.QrCode.Token), CancellationToken.None));
    }

    [Fact]
    public async Task CheckInAsync_ValidlySignedButUnknownQrToken_IsNotFound()
    {
        Phone phone = _world.AddPhone();
        _world.AddHall();
        await FailedCheckInAsync<NotFoundException>(phone, "token-nobody-ever-issued");
    }

    [Fact]
    public async Task CheckInAsync_DeactivatedQrCode_IsNotFound()
    {
        Phone phone = _world.AddPhone();
        LectureHall hall = _world.AddHall(qrActive: false);
        await FailedCheckInAsync<NotFoundException>(phone, hall.QrCode!.Token);
        Assert.Equal(0, _world.Occupancy.OpenCount);
    }

    [Fact]
    public async Task CheckInAsync_RoomHeldBySomeoneElse_ThrowsRoomNotAvailableAndKeepsTheirSession()
    {
        Phone holder = _world.AddPhone("dr.holder");
        Phone latecomer = _world.AddPhone("dr.late");
        LectureHall hall = _world.AddHall();
        OccupancySession held = await _world.CheckInAsync(holder, hall);
        EventProbe probe = _world.ProbeEvents();

        await FailedCheckInAsync<RoomNotAvailableException>(latecomer, hall.QrCode!.Token);

        Assert.Equal(held.Id, (await _world.Occupancy.FindActiveByRoomAsync(hall.Id, CancellationToken.None))!.Id);
        Assert.Empty(await probe.StopAndReadAsync());
    }

    [Fact]
    public async Task CheckInAsync_AlreadyInAnotherRoom_ConflictsAndKeepsTheFirstSession()
    {
        Phone phone = _world.AddPhone();
        LectureHall first = _world.AddHall("A-101");
        LectureHall second = _world.AddHall("A-102");
        OccupancySession original = await _world.CheckInAsync(phone, first);
        await FailedCheckInAsync<ConflictException>(phone, second.QrCode!.Token);
        Assert.Equal(original.Id, (await _world.Occupancy.FindActiveByInstructorAsync(phone.Owner.Id, CancellationToken.None))!.Id);
        Assert.Equal(RoomStatus.Available, (await _world.Rooms.FindByIdAsync(second.Id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task CheckInAsync_TwoInstructorsRaceForTheSameRoom_TheStoreArbitratesAndExactlyOneWins()
    {
        Phone winner = _world.AddPhone("dr.winner");
        Phone loser = _world.AddPhone("dr.loser");
        LectureHall hall = _world.AddHall();
        _world.SeedSession(hall, winner.Owner);
        _world.Rooms.MarkAvailable(hall.Id); // the loser's request read the room before the winner's claim became visible
        await FailedCheckInAsync<RoomNotAvailableException>(loser, hall.QrCode!.Token);
        Assert.Equal(1, _world.Occupancy.All.Count(session => session.IsActive()));
    }

    [Fact]
    public async Task CheckInAsync_RoomAlreadyOccupied_StillBurnsTheChallengeSoItCannotBeProbedAgain()
    {
        Phone holder = _world.AddPhone("dr.holder");
        Phone latecomer = _world.AddPhone("dr.late");
        LectureHall hall = _world.AddHall();
        await _world.CheckInAsync(holder, hall);
        string token = hall.QrCode!.Token;
        (Guid challengeId, byte[] signature) = await _world.SignScanAsync(latecomer, token);
        await Assert.ThrowsAsync<RoomNotAvailableException>(() => _world.OccupancyService.CheckInAsync(latecomer.Actor, token, latecomer.Device.Id, challengeId, signature, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => _world.OccupancyService.CheckInAsync(latecomer.Actor, token, latecomer.Device.Id, challengeId, signature, CancellationToken.None));
    }

    [Fact]
    public async Task CheckInAsync_AnotherInstructorsDevice_IsForbidden()
    {
        Phone owner = _world.AddPhone("dr.owner");
        Phone intruder = _world.AddPhone("dr.intruder");
        LectureHall hall = _world.AddHall();
        string token = hall.QrCode!.Token;
        (Guid challengeId, byte[] signature) = await _world.SignScanAsync(owner, token);
        await Assert.ThrowsAsync<ForbiddenException>(() => _world.OccupancyService.CheckInAsync(intruder.Actor, token, owner.Device.Id, challengeId, signature, CancellationToken.None));
    }
}
