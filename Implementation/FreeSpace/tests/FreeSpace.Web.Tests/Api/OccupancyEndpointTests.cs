using System.Security.Cryptography;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class CheckInTests : ServerTestBase
{
    [Fact]
    public async Task CheckIn_ValidSignedScan_OccupiesTheRoomForItsDefaultDuration()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "LH-1", defaultMinutes: 75, building: "Science");
        TestPhone phone = await ReadyPhoneAsync(admin);
        ApiResponse response = await phone.CheckInAsync(room.QrCode!.Token);
        Assert.Equal(200, response.Code);
        OccupancyDto occupancy = response.As<OccupancyDto>();
        Assert.Equal(room.Id, occupancy.RoomId);
        Assert.Equal("LH-1", occupancy.RoomCode);
        Assert.Equal("Science", occupancy.Building);
        Assert.Equal(TimeSpan.FromMinutes(75), occupancy.ExpectedEndTime - occupancy.CheckInTime);
        Assert.Null(occupancy.CheckOutTime);
        Assert.Equal(RoomStatus.Occupied, (await admin.GetAsync($"/api/rooms/{room.Id}")).As<RoomDto>().Status);
    }

    [Fact]
    public async Task CheckIn_RoomAlreadyOccupied_Returns409WithAMachineReadableCode()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone first = await ReadyPhoneAsync(admin);
        TestPhone second = await ReadyPhoneAsync(admin);
        await first.CheckInAsync(room.QrCode!.Token);
        ApiResponse response = await second.CheckInAsync(room.QrCode.Token);
        Assert.Equal(409, response.Code);
        Assert.Equal("ROOM_OCCUPIED", response.Json.GetProperty("code").GetString());
    }

    [Fact]
    public async Task CheckIn_InstructorAlreadyInAnotherRoom_Returns409()
    {
        ApiClient admin = await AdminAsync();
        RoomDto first = await Scenario.CreateRoomAsync(admin);
        RoomDto second = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(first.QrCode!.Token);
        ApiResponse response = await phone.CheckInAsync(second.QrCode!.Token);
        Assert.Equal(409, response.Code);
        Assert.Contains("already checked in", response.ProblemDetail);
    }

    [Fact]
    public async Task CheckIn_UnknownQrToken_Returns404()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        Assert.Equal(404, (await phone.CheckInAsync("this-token-was-never-issued")).Code);
    }

    [Fact]
    public async Task CheckIn_AsAnAdministrator_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        ApiResponse response = await admin.PostAsync("/api/checkin", new CheckInRequest(room.QrCode!.Token, Guid.CreateVersion7(), Guid.CreateVersion7(), [1, 2, 3]));
        Assert.Equal(403, response.Code);
    }

    [Fact]
    public async Task CheckIn_WithoutASession_Returns401()
        => Assert.Equal(401, (await Anonymous().PostAsync("/api/checkin", new CheckInRequest("x", Guid.NewGuid(), Guid.NewGuid(), [1]))).Code);

    [Fact]
    public async Task CheckIn_MissingSignature_Returns400NamingTheField()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        ApiResponse response = await phone.Client.PostAsync("/api/checkin", new CheckInRequest(room.QrCode!.Token, phone.DeviceId, challenge.ChallengeId, null));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty("signature", out _));
    }

    [Fact]
    public async Task CheckIn_SignatureAsMalformedBase64_Returns400()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        ApiResponse response = await phone.Client.PostRawAsync("/api/checkin", $"{{\"qrToken\":\"abc\",\"deviceId\":\"{phone.DeviceId}\",\"challengeId\":\"{Guid.NewGuid()}\",\"signature\":\"***\"}}");
        Assert.Equal(400, response.Code);
    }
}

public sealed class CheckInVerificationTests : ServerTestBase
{
    [Fact]
    public async Task CheckIn_SignatureFromAnotherKey_Returns403AndTheRoomStaysFree()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        using ECDsa attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] forged = attacker.SignData(ScanMessage.Build(challenge.Nonce, room.QrCode!.Token, phone.DeviceId), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Assert.Equal(403, (await phone.Client.PostAsync("/api/checkin", new CheckInRequest(room.QrCode.Token, phone.DeviceId, challenge.ChallengeId, forged))).Code);
        Assert.Equal(RoomStatus.Available, (await admin.GetAsync($"/api/rooms/{room.Id}")).As<RoomDto>().Status);
    }

    [Fact]
    public async Task CheckIn_SignatureWithAFlippedBit_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        byte[] signature = phone.Sign(challenge, room.QrCode!.Token);
        signature[10] ^= 0x01;
        Assert.Equal(403, (await phone.Client.PostAsync("/api/checkin", new CheckInRequest(room.QrCode.Token, phone.DeviceId, challenge.ChallengeId, signature))).Code);
    }

    [Fact]
    public async Task CheckIn_ReplayingAUsedChallenge_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        CheckInRequest request = new(room.QrCode!.Token, phone.DeviceId, challenge.ChallengeId, phone.Sign(challenge, room.QrCode.Token));
        Assert.Equal(200, (await phone.Client.PostAsync("/api/checkin", request)).Code);
        await phone.Client.PostAsync("/api/checkout");
        Assert.Equal(403, (await phone.Client.PostAsync("/api/checkin", request)).Code);       // an eavesdropper replaying the captured request
    }

    [Fact]
    public async Task CheckIn_AFailedAttemptBurnsTheChallenge_SoTheRightSignatureCannotBeRetriedOnIt()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        await phone.Client.PostAsync("/api/checkin", new CheckInRequest(room.QrCode!.Token, phone.DeviceId, challenge.ChallengeId, new byte[64]));
        Assert.Equal(403, (await phone.Client.PostAsync("/api/checkin", new CheckInRequest(room.QrCode.Token, phone.DeviceId, challenge.ChallengeId, phone.Sign(challenge, room.QrCode.Token)))).Code);
    }

    [Fact]
    public async Task CheckIn_ChallengeOlderThanSixtySeconds_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        byte[] signature = phone.Sign(challenge, room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(403, (await phone.Client.PostAsync("/api/checkin", new CheckInRequest(room.QrCode.Token, phone.DeviceId, challenge.ChallengeId, signature))).Code);
    }

    [Fact]
    public async Task CheckIn_SignatureMadeForADifferentRoomsToken_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto intended = await Scenario.CreateRoomAsync(admin);
        RoomDto other = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        byte[] signatureForIntended = phone.Sign(challenge, intended.QrCode!.Token);
        Assert.Equal(403, (await phone.Client.PostAsync("/api/checkin", new CheckInRequest(other.QrCode!.Token, phone.DeviceId, challenge.ChallengeId, signatureForIntended))).Code);
    }

    [Fact]
    public async Task CheckIn_DeviceRevokedAfterTheChallengeWasIssued_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        byte[] signature = phone.Sign(challenge, room.QrCode!.Token);
        await admin.PostAsync($"/api/devices/{phone.DeviceId}/revoke");
        Assert.Equal(403, (await phone.Client.PostAsync("/api/checkin", new CheckInRequest(room.QrCode.Token, phone.DeviceId, challenge.ChallengeId, signature))).Code);
    }

    [Fact]
    public async Task CheckIn_UsingAnotherInstructorsDevice_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone owner = await ReadyPhoneAsync(admin);
        (ApiClient thief, _) = await NewInstructorSessionAsync(admin);
        ChallengeDto challenge = await owner.RequestChallengeAsync();
        ApiResponse response = await thief.PostAsync("/api/checkin", new CheckInRequest(room.QrCode!.Token, owner.DeviceId, challenge.ChallengeId, owner.Sign(challenge, room.QrCode.Token)));
        Assert.Equal(403, response.Code);
    }

    [Fact]
    public async Task CheckIn_ChallengeBelongingToAnotherDevice_Returns403()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        TestPhone other = await ReadyPhoneAsync(admin);
        ChallengeDto othersChallenge = await other.RequestChallengeAsync();
        Assert.Equal(403, (await phone.Client.PostAsync("/api/checkin", new CheckInRequest(room.QrCode!.Token, phone.DeviceId, othersChallenge.ChallengeId, phone.Sign(othersChallenge, room.QrCode.Token)))).Code);
    }
}

public sealed class CheckOutTests : ServerTestBase
{
    [Fact]
    public async Task CheckOut_FreesTheRoomImmediatelyAndReturnsTheClosedSession()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "OUT-1");
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromMinutes(20));
        ApiResponse response = await phone.Client.PostAsync("/api/checkout");
        Assert.Equal(200, response.Code);
        OccupancyDto closed = response.As<OccupancyDto>();
        Assert.Equal("OUT-1", closed.RoomCode);
        Assert.Equal(CheckOutType.Manual, closed.CheckOutType);
        Assert.Equal(TimeSpan.FromMinutes(20), closed.CheckOutTime - closed.CheckInTime);
        Assert.Equal(RoomStatus.Available, (await admin.GetAsync($"/api/rooms/{room.Id}")).As<RoomDto>().Status);
    }

    [Fact]
    public async Task CheckOut_NotCheckedIn_Returns404()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        Assert.Equal(404, (await phone.Client.PostAsync("/api/checkout")).Code);
    }

    [Fact]
    public async Task CheckOut_Twice_SecondCallReturns404()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        await phone.Client.PostAsync("/api/checkout");
        Assert.Equal(404, (await phone.Client.PostAsync("/api/checkout")).Code);
    }

    [Fact]
    public async Task CheckOut_ThenAnotherInstructorCanTakeTheRoom()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone first = await ReadyPhoneAsync(admin);
        TestPhone second = await ReadyPhoneAsync(admin);
        await first.CheckInAsync(room.QrCode!.Token);
        await first.Client.PostAsync("/api/checkout");
        Assert.Equal(200, (await second.CheckInAsync(room.QrCode.Token)).Code);
    }

    [Fact]
    public async Task CheckOut_AfterTheExpectedEndButBeforeTheTimerRan_StillWorks()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 30);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromMinutes(45));
        Assert.Equal(200, (await phone.Client.PostAsync("/api/checkout")).Code);
    }

    [Fact]
    public async Task CheckOut_AsAnAdministrator_Returns403() => Assert.Equal(403, (await (await AdminAsync()).PostAsync("/api/checkout")).Code);

    [Fact]
    public async Task CheckOut_WithoutASession_Returns401() => Assert.Equal(401, (await Anonymous().PostAsync("/api/checkout")).Code);

    [Fact]
    public async Task CheckOut_WithoutTheCheckInPermission_StillWorks_SoNobodyIsTrappedInARoom()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Assert.Equal(200, (await admin.PutAsync($"/api/users/{phone.Instructor.Id}/permissions", new SetPermissionsRequest([FreeSpace.Domain.Users.PermissionCodes.ViewRooms]))).Code);
        Assert.Equal(200, (await phone.Client.PostAsync("/api/checkout")).Code);
    }
}

public sealed class CurrentOccupancyTests : ServerTestBase
{
    [Fact]
    public async Task Current_NotCheckedIn_ReturnsANullSession()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        ApiResponse response = await phone.Client.GetAsync("/api/checkin/current");
        Assert.Equal(200, response.Code);
        Assert.Null(response.As<CurrentOccupancyDto>().Session);
    }

    [Fact]
    public async Task Current_CheckedIn_ShowsTheRoomAndTheCountdownTimes()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "CUR-1");
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        OccupancyDto session = (await phone.Client.GetAsync("/api/checkin/current")).As<CurrentOccupancyDto>().Session!;
        Assert.Equal("CUR-1", session.RoomCode);
        Assert.True(session.ExpectedEndTime > session.CheckInTime);
    }

    [Fact]
    public async Task Current_AfterCheckOut_IsNullAgain()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        await phone.Client.PostAsync("/api/checkout");
        Assert.Null((await phone.Client.GetAsync("/api/checkin/current")).As<CurrentOccupancyDto>().Session);
    }

    [Fact]
    public async Task Current_OnlyShowsTheCallersOwnSession()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone busy = await ReadyPhoneAsync(admin);
        TestPhone idle = await ReadyPhoneAsync(admin);
        await busy.CheckInAsync(room.QrCode!.Token);
        Assert.Null((await idle.Client.GetAsync("/api/checkin/current")).As<CurrentOccupancyDto>().Session);
    }

    [Fact] public async Task Current_WithoutASession_Returns401() => Assert.Equal(401, (await Anonymous().GetAsync("/api/checkin/current")).Code);
    [Fact] public async Task Current_AsAnAdministrator_Returns403() => Assert.Equal(403, (await (await AdminAsync()).GetAsync("/api/checkin/current")).Code);
}

public sealed class OccupancyTimestampConsistencyTests : ServerTestBase
{
    // The server clock starts at "now" but with a non-zero sub-microsecond tick digit: before the fix the
    // write responses carried 100 ns ticks that PostgreSQL then dropped, so later reads disagreed.
    // (It must be close to the real time: the test HTTP client's cookie jar judges cookie expiry by the real clock.)
    protected override DateTimeOffset? ClockStart
    {
        get
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            return new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond + 1_234_567, TimeSpan.Zero);
        }
    }

    [Fact]
    public async Task Timestamps_CheckInResponse_EqualsWhatIsReadBackLater()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        OccupancyDto written = (await phone.CheckInAsync(room.QrCode!.Token)).As<OccupancyDto>();
        OccupancyDto read = (await phone.Client.GetAsync("/api/checkin/current")).As<CurrentOccupancyDto>().Session!;
        Assert.Equal(written.CheckInTime, read.CheckInTime);
        Assert.Equal(written.ExpectedEndTime, read.ExpectedEndTime);
    }

    [Fact]
    public async Task Timestamps_NoSubMicrosecondTicksAreEverReturned()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        OccupancyDto written = (await phone.CheckInAsync(room.QrCode!.Token)).As<OccupancyDto>();
        Assert.Equal(0, written.CheckInTime.UtcTicks % 10);
        Assert.Equal(0, written.ExpectedEndTime.UtcTicks % 10);
    }

    [Fact]
    public async Task Timestamps_CheckOutDuration_IsExactlyTheElapsedClockTime()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromMinutes(7) + TimeSpan.FromSeconds(3));
        OccupancyDto closed = (await phone.Client.PostAsync("/api/checkout")).As<OccupancyDto>();
        Assert.Equal(TimeSpan.FromMinutes(7) + TimeSpan.FromSeconds(3), closed.CheckOutTime - closed.CheckInTime);
    }

    [Fact]
    public async Task Timestamps_CheckOutInTheSameTickAsCheckIn_IsAcceptedWithAZeroDuration()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        OccupancyDto closed = (await phone.Client.PostAsync("/api/checkout")).As<OccupancyDto>();
        Assert.Equal(TimeSpan.Zero, closed.CheckOutTime - closed.CheckInTime);
    }

    [Fact]
    public async Task Timestamps_QrCodeGeneratedAt_IsAWholeMicrosecondAndStableAcrossReads()
    {
        ApiClient admin = await AdminAsync();
        RoomDto created = await Scenario.CreateRoomAsync(admin);
        RoomDto read = (await admin.GetAsync($"/api/rooms/{created.Id}")).As<RoomDto>();
        Assert.Equal(created.QrCode!.GeneratedAt, read.QrCode!.GeneratedAt);
        Assert.Equal(0, created.QrCode.GeneratedAt.UtcTicks % 10);
    }
}
