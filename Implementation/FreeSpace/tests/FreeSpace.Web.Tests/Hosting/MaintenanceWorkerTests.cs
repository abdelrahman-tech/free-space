using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Hosting;

public sealed class MaintenanceRunTests : ServerTestBase
{
    private async Task<(DateTimeOffset ExpectedEnd, DateTimeOffset? CheckOut, string? Type)> SessionRowAsync(Guid roomId)
    {
        await using PgConnection connection = await Server.OpenDatabaseAsync();
        PgRow row = (await connection.QueryAsync("SELECT expected_end_time, check_out_time, check_out_type::text AS type FROM occupancy_sessions WHERE room_id = $1", [roomId])).Rows.Single();
        return (row.GetDateTimeOffset("expected_end_time"), row.IsNull("check_out_time") ? null : row.GetDateTimeOffset("check_out_time"), row.GetStringOrNull("type"));
    }

    private async Task<RoomStatus> StatusAsync(ApiClient admin, RoomDto room) => (await admin.GetAsync($"/api/rooms/{room.Id}")).As<RoomDto>().Status;

    [Fact]
    public async Task RunOnce_ExpiredSession_IsClosedAutomaticallyAtItsExpectedEndAndTheRoomIsFreed()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 30);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromMinutes(45));                            // the timer is 15 minutes late
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        (DateTimeOffset expectedEnd, DateTimeOffset? checkOut, string? type) = await SessionRowAsync(room.Id);
        Assert.Equal(expectedEnd, checkOut);                                      // recorded at the planned end, not when the timer happened to run
        Assert.Equal("AUTO", type);
        Assert.Equal(RoomStatus.Available, await StatusAsync(admin, room));
        Assert.Null((await phone.Client.GetAsync("/api/checkin/current")).As<CurrentOccupancyDto>().Session);
    }

    [Fact]
    public async Task RunOnce_SessionStillRunning_IsLeftAlone()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 60);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromMinutes(5));
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        Assert.Null((await SessionRowAsync(room.Id)).CheckOut);
        Assert.Equal(RoomStatus.Occupied, await StatusAsync(admin, room));
    }

    [Fact]
    public async Task RunOnce_OneTickBeforeTheExpectedEnd_DoesNothingAndAtTheExpectedEndCloses()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 60);
        TestPhone phone = await ReadyPhoneAsync(admin);
        OccupancyDto session = (await phone.CheckInAsync(room.QrCode!.Token)).As<OccupancyDto>();
        Server.Clock.Advance(session.ExpectedEndTime - Server.Clock.GetUtcNow() - TimeSpan.FromTicks(10));   // one microsecond early
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        Assert.Null((await SessionRowAsync(room.Id)).CheckOut);
        Server.Clock.Advance(TimeSpan.FromTicks(10));
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        Assert.NotNull((await SessionRowAsync(room.Id)).CheckOut);
    }

    [Fact]
    public async Task RunOnce_RepeatedPasses_AreIdempotent()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 10);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromMinutes(20));
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        (_, DateTimeOffset? firstClose, _) = await SessionRowAsync(room.Id);
        Server.Clock.Advance(TimeSpan.FromMinutes(20));
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        Assert.Equal(firstClose, (await SessionRowAsync(room.Id)).CheckOut);
    }

    [Fact]
    public async Task RunOnce_SeveralExpiredSessions_AreAllClosedInOnePass()
    {
        ApiClient admin = await AdminAsync();
        List<RoomDto> rooms = [];
        for (int index = 0; index < 4; index++)
        {
            RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 15 + index);
            TestPhone phone = await ReadyPhoneAsync(admin);
            await phone.CheckInAsync(room.QrCode!.Token);
            rooms.Add(room);
        }
        Server.Clock.Advance(TimeSpan.FromHours(2));
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        foreach (RoomDto room in rooms) Assert.Equal(RoomStatus.Available, await StatusAsync(admin, room));
    }

    [Fact]
    public async Task RunOnce_ManuallyClosedSession_KeepsItsManualCheckOut()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 30);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromMinutes(10));
        await phone.Client.PostAsync("/api/checkout");
        Server.Clock.Advance(TimeSpan.FromHours(1));
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        Assert.Equal("MANUAL", (await SessionRowAsync(room.Id)).Type);
    }

    [Fact]
    public async Task RunOnce_DatabaseError_IsSwallowedAndTheNextPassRecovers()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 10);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Server.Clock.Advance(TimeSpan.FromMinutes(20));
        await using (PgConnection connection = await Server.OpenDatabaseAsync())
        {
            await connection.ExecuteAsync("ALTER TABLE occupancy_sessions RENAME TO occupancy_sessions_offline");
            try { await Server.Worker.RunOnceAsync(CancellationToken.None); }                    // must not throw: a failing tick may not kill the loop
            finally { await connection.ExecuteAsync("ALTER TABLE occupancy_sessions_offline RENAME TO occupancy_sessions"); }
        }
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        Assert.NotNull((await SessionRowAsync(room.Id)).CheckOut);
    }

    [Fact]
    public async Task RunOnce_AlreadyCancelledToken_PropagatesTheCancellation()
    {
        bool cancelled = false;
        using CancellationTokenSource source = new();
        await source.CancelAsync();
        try { await Server.Worker.RunOnceAsync(source.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        Assert.True(cancelled);
    }

    [Fact]
    public async Task RunOnce_ChallengesOlderThanAnHourBeyondExpiry_ArePurged()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.RequestChallengeAsync();
        Assert.Equal(1, await CountChallengesAsync());
        Server.Clock.Advance(TimeSpan.FromMinutes(62));                            // expired at +1 min, retention one hour after that
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, await CountChallengesAsync());
    }

    [Fact]
    public async Task RunOnce_ChallengeWithinTheRetentionWindow_IsKeptEvenWhenThePurgeRuns()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        Server.Clock.Advance(TimeSpan.FromMinutes(61));                            // make the hourly purge due without ageing the challenge
        await phone.RequestChallengeAsync();
        Server.Clock.Advance(TimeSpan.FromMinutes(30));
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, await CountChallengesAsync());
    }

    private async Task<long> CountChallengesAsync()
    {
        await using PgConnection connection = await Server.OpenDatabaseAsync();
        return (await connection.QueryAsync("SELECT count(*) AS total FROM scan_challenges")).Rows[0].GetInt64("total");
    }
}
