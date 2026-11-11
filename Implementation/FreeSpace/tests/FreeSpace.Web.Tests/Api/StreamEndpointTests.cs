using System.Diagnostics;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class StreamEventTests : ServerTestBase
{
    private static bool IsRoomEvent(SseEvent candidate, Guid roomId) => candidate.Name == "room" && candidate.Data.GetProperty("roomId").GetGuid() == roomId;

    [Fact]
    public async Task Stream_Opens_WithEventStreamHeadersAndAReadyEvent()
    {
        ApiClient admin = await AdminAsync();
        using SseReader stream = await SseReader.OpenAsync(admin);
        Assert.Equal(200, (int)stream.Response.StatusCode);
        Assert.Equal("text/event-stream", stream.Response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", stream.Response.Headers.CacheControl?.ToString());
        SseEvent? first = await stream.NextAsync();
        Assert.Equal("ready", first?.Name);
    }

    [Fact]
    public async Task Stream_CheckIn_PushesAnOccupiedEventWithinTheTwoSecondBudget()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "SSE-1");
        TestPhone phone = await ReadyPhoneAsync(admin);
        using SseReader stream = await SseReader.OpenAsync(admin);
        await stream.NextAsync();                                              // ready

        Stopwatch elapsed = Stopwatch.StartNew();
        await phone.CheckInAsync(room.QrCode!.Token);
        SseEvent? pushed = await stream.WaitForAsync(candidate => IsRoomEvent(candidate, room.Id), TimeSpan.FromSeconds(2));
        elapsed.Stop();

        Assert.NotNull(pushed);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2));                 // NFR-1
        Assert.Equal("SSE-1", pushed!.Data.GetProperty("roomCode").GetString());
        Assert.Equal("occupied", pushed.Data.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Stream_CheckOut_PushesAnAvailableEvent()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        using SseReader stream = await SseReader.OpenAsync(admin);
        await stream.NextAsync();
        await phone.Client.PostAsync("/api/checkout");
        SseEvent? pushed = await stream.WaitForAsync(candidate => IsRoomEvent(candidate, room.Id), TimeSpan.FromSeconds(2));
        Assert.Equal("available", pushed?.Data.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Stream_AutomaticCheckout_PushesAnAvailableEvent()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 10);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        using SseReader stream = await SseReader.OpenAsync(admin);
        await stream.NextAsync();
        Server.Clock.Advance(TimeSpan.FromMinutes(11));
        await Server.Worker.RunOnceAsync(CancellationToken.None);
        SseEvent? pushed = await stream.WaitForAsync(candidate => IsRoomEvent(candidate, room.Id), TimeSpan.FromSeconds(2));
        Assert.Equal("available", pushed?.Data.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Stream_EveryOpenBoard_ReceivesTheSameEvent()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        (ApiClient other, _) = await NewInstructorSessionAsync(admin);
        using SseReader first = await SseReader.OpenAsync(admin);
        using SseReader second = await SseReader.OpenAsync(other);
        await first.NextAsync();
        await second.NextAsync();
        await phone.CheckInAsync(room.QrCode!.Token);
        Assert.NotNull(await first.WaitForAsync(candidate => IsRoomEvent(candidate, room.Id), TimeSpan.FromSeconds(2)));
        Assert.NotNull(await second.WaitForAsync(candidate => IsRoomEvent(candidate, room.Id), TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Stream_ConnectionOpenedAfterTheChange_DoesNotReplayOldEvents()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        using SseReader stream = await SseReader.OpenAsync(admin);
        Assert.Equal("ready", (await stream.NextAsync())?.Name);
        Assert.Null(await stream.NextAsync(TimeSpan.FromMilliseconds(400)));       // a board must fetch current state from /api/rooms first
    }

    [Fact]
    public async Task Stream_ServerShutdown_EndsOpenStreamsPromptlyInsteadOfWaitingForTheShutdownTimeout()
    {
        ApiClient admin = await AdminAsync();
        using SseReader stream = await SseReader.OpenAsync(admin);
        await stream.NextAsync();
        Stopwatch shutdown = Stopwatch.StartNew();
        await Server.StopKeepingDatabaseAsync();
        shutdown.Stop();
        Assert.True(shutdown.Elapsed < TimeSpan.FromSeconds(5));       // the host's default grace period is 30 s; a deploy must not hang on idle dashboards
        Assert.Null(await stream.NextAsync(TimeSpan.FromSeconds(2)));  // the board sees the stream end and can reconnect
    }

    [Fact]
    public async Task Stream_EventPayload_CarriesOnlyTheRoomStatusFields()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        using SseReader stream = await SseReader.OpenAsync(admin);
        await stream.NextAsync();
        await phone.CheckInAsync(room.QrCode!.Token);
        SseEvent? pushed = await stream.WaitForAsync(candidate => IsRoomEvent(candidate, room.Id), TimeSpan.FromSeconds(2));
        string[] properties = pushed!.Data.EnumerateObject().Select(property => property.Name).Order().ToArray();
        Assert.Equal(["changedAt", "roomCode", "roomId", "status"], properties);   // no instructor identity leaks to other viewers
    }
}

public sealed class StreamAccessTests : ServerTestBase
{
    [Fact]
    public async Task Stream_Anonymous_Returns401() => Assert.Equal(401, (await Anonymous().GetAsync("/api/stream/rooms")).Code);

    [Fact]
    public async Task Stream_TamperedCookie_Returns401()
    {
        ApiClient client = Anonymous();
        client.SetSessionCookie("forged.cookie.value");
        Assert.Equal(401, (await client.GetAsync("/api/stream/rooms")).Code);
    }

    [Fact]
    public async Task Stream_UserWithoutViewRooms_Returns403()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient blind, _) = await NewInstructorSessionAsync(admin, permissionCodes: [PermissionCodes.CheckIn]);
        Assert.Equal(403, (await blind.GetAsync("/api/stream/rooms")).Code);
    }

    [Fact]
    public async Task Stream_PermissionGrantedLater_OpensWithoutANewLogin()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto user) = await NewInstructorSessionAsync(admin, permissionCodes: []);
        Assert.Equal(403, (await instructor.GetAsync("/api/stream/rooms")).Code);
        await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms]));
        using SseReader stream = await SseReader.OpenAsync(instructor);
        Assert.Equal("ready", (await stream.NextAsync())?.Name);
    }

    [Fact]
    public async Task Stream_PostInsteadOfGet_Returns405AsProblemJson()
    {
        ApiResponse response = await (await AdminAsync()).PostAsync("/api/stream/rooms");
        Assert.Equal(405, response.Code);
        Assert.True(response.IsProblem);
    }
}

public sealed class StreamLimitTests : ServerTestBase
{
    protected override Dictionary<string, string?>? Overrides => new() { ["FreeSpace:MaximumLiveStreams"] = "2" };

    [Fact]
    public async Task Limit_BeyondTheConfiguredMaximum_Returns503WithRetryAfter()
    {
        ApiClient admin = await AdminAsync();
        using SseReader first = await SseReader.OpenAsync(admin);
        using SseReader second = await SseReader.OpenAsync(admin);
        await first.NextAsync();
        await second.NextAsync();
        ApiResponse third = await admin.GetAsync("/api/stream/rooms");
        Assert.Equal(503, third.Code);
        Assert.Equal("5", third.Header("Retry-After"));
        Assert.True(third.IsProblem);
    }

    [Fact]
    public async Task Limit_ClosingAStream_FreesItsSlot()
    {
        ApiClient admin = await AdminAsync();
        SseReader first = await SseReader.OpenAsync(admin);
        using SseReader second = await SseReader.OpenAsync(admin);
        await first.NextAsync();
        await second.NextAsync();
        first.Dispose();
        using SseReader replacement = await OpenWhenFreeAsync(admin);
        Assert.Equal("ready", (await replacement.NextAsync())?.Name);
    }

    [Fact]
    public async Task Limit_RejectedAttempts_DoNotLeakSlots()
    {
        ApiClient admin = await AdminAsync();
        using SseReader first = await SseReader.OpenAsync(admin);
        SseReader second = await SseReader.OpenAsync(admin);
        await first.NextAsync();
        await second.NextAsync();
        for (int attempt = 0; attempt < 10; attempt++) Assert.Equal(503, (await admin.GetAsync("/api/stream/rooms")).Code);
        second.Dispose();
        using SseReader replacement = await OpenWhenFreeAsync(admin);                  // would fail if rejections had consumed the freed slot
        Assert.Equal("ready", (await replacement.NextAsync())?.Name);
    }

    [Fact]
    public async Task Limit_UnauthorisedRequests_DoNotConsumeSlots()
    {
        ApiClient admin = await AdminAsync();
        for (int attempt = 0; attempt < 5; attempt++) Assert.Equal(401, (await Anonymous().GetAsync("/api/stream/rooms")).Code);
        using SseReader first = await SseReader.OpenAsync(admin);
        using SseReader second = await SseReader.OpenAsync(admin);
        Assert.Equal("ready", (await first.NextAsync())?.Name);
        Assert.Equal("ready", (await second.NextAsync())?.Name);
    }

    [Fact]
    public async Task Limit_LimiterCounter_ReturnsToZeroAfterEveryStreamCloses()
    {
        ApiClient admin = await AdminAsync();
        SseReader first = await SseReader.OpenAsync(admin);
        SseReader second = await SseReader.OpenAsync(admin);
        await first.NextAsync();
        await second.NextAsync();
        Assert.Equal(2, Server.Service<FreeSpace.Web.Api.Endpoints.LiveStreamLimiter>().Open);
        first.Dispose();
        second.Dispose();
        Assert.True(await Eventually(() => Task.FromResult(Server.Service<FreeSpace.Web.Api.Endpoints.LiveStreamLimiter>().Open == 0 ? (bool?)true : null), TimeSpan.FromSeconds(5)) is true);
    }

    private static async Task<T?> Eventually<T>(Func<Task<T?>> probe, TimeSpan timeout) where T : struct
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            T? value = await probe();
            if (value is not null) return value;
            await Task.Delay(50);
        }
        return null;
    }

    private static async Task<SseReader> OpenWhenFreeAsync(ApiClient client)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (true)
        {
            SseReader reader = await SseReader.OpenAsync(client);
            if ((int)reader.Response.StatusCode == 200) return reader;
            reader.Dispose();
            if (DateTimeOffset.UtcNow > deadline) throw new TimeoutException("The stream slot was never freed.");
            await Task.Delay(50);
        }
    }
}

/// <summary>
/// OWASP A01/A07: an open live stream used to authenticate only when it was opened, so a signed-out, deactivated, re-passworded or
/// de-permissioned viewer (or an expired session) kept receiving room updates until the browser closed the page.
/// The server now re-verifies the session every recheck interval (set to one second here) and ends the stream when it fails.
/// </summary>
public sealed class StreamSessionRecheckTests : ServerTestBase
{
    protected override Dictionary<string, string?>? Overrides => new() { ["FreeSpace:LiveStreamRecheckSeconds"] = "1" };

    private static readonly TimeSpan GraceToNotice = TimeSpan.FromSeconds(4);

    /// <summary>True when the server ended the stream (rather than the wait merely timing out).</summary>
    private static async Task<bool> EndsWithinAsync(SseReader stream, TimeSpan limit)
    {
        Stopwatch waited = Stopwatch.StartNew();
        await stream.WaitForAsync(_ => false, limit + TimeSpan.FromSeconds(3));
        return waited.Elapsed < limit + TimeSpan.FromSeconds(2.5);
    }

    private async Task<(ApiClient Admin, ApiClient Viewer, UserDto ViewerUser, SseReader Stream)> OpenViewerStreamAsync()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient viewer, UserDto user) = await NewInstructorSessionAsync(admin);
        SseReader stream = Track(await SseReader.OpenAsync(viewer));
        Assert.Equal("ready", (await stream.NextAsync())?.Name);
        return (admin, viewer, user, stream);
    }

    [Fact]
    public async Task Stream_ViewerSignsOut_ServerEndsTheStream()
    {
        (_, ApiClient viewer, _, SseReader stream) = await OpenViewerStreamAsync();
        Assert.Equal(204, (await viewer.PostAsync("/api/auth/logout")).Code);
        Assert.True(await EndsWithinAsync(stream, GraceToNotice));
    }

    [Fact]
    public async Task Stream_AdministratorResetsTheViewersPassword_ServerEndsTheStream()
    {
        (ApiClient admin, _, UserDto user, SseReader stream) = await OpenViewerStreamAsync();
        Assert.Equal(204, (await admin.PostAsync($"/api/users/{user.Id}/reset-password", new ResetPasswordRequest("Brand-New-Pass-9"))).Code);
        Assert.True(await EndsWithinAsync(stream, GraceToNotice));
    }

    [Fact]
    public async Task Stream_AdministratorDeactivatesTheViewer_ServerEndsTheStream()
    {
        (ApiClient admin, _, UserDto user, SseReader stream) = await OpenViewerStreamAsync();
        Assert.Equal(204, (await admin.DeleteAsync($"/api/users/{user.Id}")).Code);
        Assert.True(await EndsWithinAsync(stream, GraceToNotice));
    }

    [Fact]
    public async Task Stream_AdministratorRemovesViewRooms_ServerEndsTheStream()
    {
        (ApiClient admin, _, UserDto user, SseReader stream) = await OpenViewerStreamAsync();
        Assert.Equal(200, (await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([PermissionCodes.CheckIn]))).Code);
        Assert.True(await EndsWithinAsync(stream, GraceToNotice));
    }

    [Fact]
    public async Task Stream_TheSessionExpires_ServerEndsTheStream()
    {
        (_, _, _, SseReader stream) = await OpenViewerStreamAsync();
        Server.Clock.Advance(TimeSpan.FromHours(9));                       // sessions last eight hours
        Assert.True(await EndsWithinAsync(stream, GraceToNotice));
    }

    [Fact]
    public async Task Stream_AValidSession_StaysOpenAcrossSeveralRechecksAndStillReceivesEvents()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "RECHECK-1");
        TestPhone phone = await ReadyPhoneAsync(admin);
        (ApiClient viewer, _) = await NewInstructorSessionAsync(admin);
        using SseReader stream = await SseReader.OpenAsync(viewer);
        await stream.NextAsync();
        await Task.Delay(TimeSpan.FromSeconds(3.5));                       // three or more rechecks
        await phone.CheckInAsync(room.QrCode!.Token);
        SseEvent? pushed = await stream.WaitForAsync(candidate => candidate.Name == "room" && candidate.Data.GetProperty("roomId").GetGuid() == room.Id, TimeSpan.FromSeconds(2));
        Assert.Equal("occupied", pushed?.Data.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Stream_ABusyBoardThatNeverGoesIdle_IsStillRechecked()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "BUSY-1");
        TestPhone phone = await ReadyPhoneAsync(admin);
        (ApiClient viewer, _) = await NewInstructorSessionAsync(admin);
        using SseReader stream = await SseReader.OpenAsync(viewer);
        await stream.NextAsync();

        using CancellationTokenSource stop = new();
        Task traffic = Task.Run(async () =>
        {
            // A room changing state several times a second: the old heartbeat timer restarted on every event and so never fired.
            while (!stop.IsCancellationRequested)
            {
                await phone.CheckInAsync(room.QrCode!.Token);
                await Task.Delay(100);
                await phone.Client.PostAsync("/api/checkout");
                await Task.Delay(100);
            }
        });
        await Task.Delay(500);
        await viewer.PostAsync("/api/auth/logout");
        bool ended = await EndsWithinAsync(stream, GraceToNotice);
        await stop.CancelAsync();
        await traffic;
        Assert.True(ended);
    }

    [Fact]
    public async Task Stream_AfterTheServerEndedIt_ReopeningWithTheDeadSessionIsRefused()
    {
        (_, ApiClient viewer, _, SseReader stream) = await OpenViewerStreamAsync();
        await viewer.PostAsync("/api/auth/logout");
        Assert.True(await EndsWithinAsync(stream, GraceToNotice));
        Assert.Equal(401, (await viewer.GetAsync("/api/stream/rooms")).Code);
    }
}
