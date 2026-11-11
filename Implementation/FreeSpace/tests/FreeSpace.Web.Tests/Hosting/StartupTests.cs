using System.Diagnostics;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Hosting;

public sealed class StartupSeedTests
{
    [Fact]
    public async Task Seed_EmptySystem_CreatesTheBootstrapAdministratorWithEveryPermission()
    {
        await using TestServer server = await TestServer.StartAsync();
        ApiClient admin = await server.AdminClientAsync();
        UserDto user = (await admin.GetAsync("/api/auth/me")).As<SessionDto>().User;
        Assert.Equal(UserType.Admin, user.UserType);
        Assert.Equal(PermissionCodes.All.Order(), user.Permissions.Order());
        Assert.Equal("Installation", user.Office);
        Assert.Equal("System Administrator", user.FullName);
    }

    [Fact]
    public async Task Seed_WithoutBootstrapSettings_StartsWithNoAccountsButIsHealthy()
    {
        await using TestServer server = await TestServer.StartAsync(bootstrapAdmin: false);
        ApiClient client = server.NewClient();
        Assert.Equal(401, (await client.LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword)).Code);
        Assert.Equal(200, (await client.GetAsync("/api/health")).Code);
    }

    [Fact]
    public async Task Seed_SecondStartWithAnotherPassword_KeepsTheOriginalPassword()
    {
        await using TestServer first = await TestServer.StartAsync();
        await first.StopKeepingDatabaseAsync();
        await using TestServer second = await TestServer.StartAsync(new() { ["FreeSpace:Bootstrap:AdminPassword"] = "Different-Password-9!" }, existingDatabase: first.DatabaseName);
        ApiClient client = second.NewClient();
        Assert.Equal(200, (await client.LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword)).Code);
        Assert.Equal(401, (await second.NewClient().LoginAsync(TestServer.AdminUsername, "Different-Password-9!")).Code);
    }

    [Fact]
    public async Task Seed_SecondStartWithAnotherUsername_DoesNotCreateAnotherAdministrator()
    {
        await using TestServer first = await TestServer.StartAsync();
        await first.StopKeepingDatabaseAsync();
        await using TestServer second = await TestServer.StartAsync(new() { ["FreeSpace:Bootstrap:AdminUsername"] = "intruder.admin" }, existingDatabase: first.DatabaseName);
        Assert.Equal(401, (await second.NewClient().LoginAsync("intruder.admin", TestServer.AdminPassword)).Code);
        ApiClient admin = await second.AdminClientAsync();
        Assert.Single((await admin.GetAsync("/api/users")).As<List<UserDto>>());
    }

    [Fact]
    public async Task Seed_AccountsCreatedAfterTheBootstrap_AreNotDuplicatedByARestart()
    {
        await using TestServer first = await TestServer.StartAsync();
        ApiClient admin = await first.AdminClientAsync();
        await Scenario.CreateInstructorAsync(admin);
        await first.StopKeepingDatabaseAsync();
        await using TestServer second = await TestServer.StartAsync(existingDatabase: first.DatabaseName);
        Assert.Equal(2, (await (await second.AdminClientAsync()).GetAsync("/api/users")).As<List<UserDto>>().Count);
    }
}

public sealed class StartupRestartTests : ServerTestBase
{
    [Fact]
    public async Task Restart_StoredRoomsAndQrCodes_SurviveWithTheSameToken()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, "KEEP-1");
        await Server.StopKeepingDatabaseAsync();
        await using TestServer second = await TestServer.StartAsync(existingDatabase: Server.DatabaseName);
        RoomDto after = (await (await second.AdminClientAsync()).GetAsync($"/api/rooms/{room.Id}")).As<RoomDto>();
        Assert.Equal("KEEP-1", after.Code);
        Assert.Equal(room.QrCode!.Token, after.QrCode!.Token);
        Assert.Equal(room.QrCode.Payload, after.QrCode.Payload);
    }

    [Fact]
    public async Task Restart_SessionCookieIssuedBeforehand_IsStillAcceptedBecauseTheKeyIsConfigured()
    {
        ApiClient admin = await AdminAsync();
        string cookie = admin.SessionCookie!;
        await Server.StopKeepingDatabaseAsync();
        await using TestServer second = await TestServer.StartAsync(existingDatabase: Server.DatabaseName);
        ApiClient resumed = second.NewClient();
        resumed.SetSessionCookie(cookie);
        Assert.Equal(200, (await resumed.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Restart_CookieOfAUserDeactivatedBeforehand_StaysDead()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto user) = await NewInstructorSessionAsync(admin);
        string cookie = instructor.SessionCookie!;
        await admin.DeleteAsync($"/api/users/{user.Id}");
        await Server.StopKeepingDatabaseAsync();
        await using TestServer second = await TestServer.StartAsync(existingDatabase: Server.DatabaseName);
        ApiClient resumed = second.NewClient();
        resumed.SetSessionCookie(cookie);
        Assert.Equal(401, (await resumed.GetAsync("/api/auth/me")).Code);       // the database, not the in-memory revocation list, is the source of truth
    }

    [Fact]
    public async Task Restart_SessionsThatExpiredWhileTheServerWasDown_AreClosedAtBoot()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin, defaultMinutes: 30);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        await Server.StopKeepingDatabaseAsync();

        await using TestServer second = await TestServer.StartAsync(existingDatabase: Server.DatabaseName, clockStart: DateTimeOffset.UtcNow.AddHours(3));
        ApiClient secondAdmin = await second.AdminClientAsync();
        RoomStatus status = RoomStatus.Occupied;
        for (int attempt = 0; attempt < 50 && status != RoomStatus.Available; attempt++)
        {
            status = (await secondAdmin.GetAsync($"/api/rooms/{room.Id}")).As<RoomDto>().Status;
            if (status != RoomStatus.Available) await Task.Delay(100);
        }
        Assert.Equal(RoomStatus.Available, status);                              // NFR-5: nobody stays "inside" a room because the server was off
    }

    [Fact]
    public async Task Restart_MigrationsRunAgain_WithoutReapplyingOrDuplicatingAnything()
    {
        static async Task<long> MigrationCountAsync(TestServer server)
        {
            await using PgConnection connection = await server.OpenDatabaseAsync();
            return (await connection.QueryAsync("SELECT count(*) AS total FROM schema_migrations")).Rows[0].GetInt64("total");
        }

        long before = await MigrationCountAsync(Server);
        Assert.True(before >= 1);
        await Server.StopKeepingDatabaseAsync();
        TestServer current = await TestServer.StartAsync(existingDatabase: Server.DatabaseName);
        await current.StopKeepingDatabaseAsync();
        await using TestServer last = await TestServer.StartAsync(existingDatabase: Server.DatabaseName);   // disposing the last one drops the shared database
        Assert.Equal(200, (await last.NewClient().GetAsync("/api/health")).Code);
        Assert.Equal(before, await MigrationCountAsync(last));
    }
}

public sealed class StartupFailureTests
{
    private static async Task<Exception> StartExpectingFailureAsync(Dictionary<string, string?> overrides, bool bootstrapAdmin = true)
    {
        try
        {
            await using TestServer server = await TestServer.StartAsync(overrides, bootstrapAdmin);
        }
        catch (Exception error)
        {
            return error;
        }
        throw new InvalidOperationException("The server started although the configuration is invalid.");
    }

    private static T Expect<T>(Exception error) where T : Exception
        => error as T ?? throw new InvalidOperationException($"Expected {typeof(T).Name} but startup failed with {error.GetType().Name}: {error.Message}");

    [Fact]
    public async Task Failure_MissingConnectionString_StopsStartupNamingTheSetting()
    {
        Exception error = await StartExpectingFailureAsync(new() { ["FreeSpace:ConnectionString"] = "" });
        DomainValidationException validation = Expect<DomainValidationException>(error);
        Assert.Equal("ConnectionString", validation.ParameterName);
    }

    [Fact]
    public async Task Failure_MissingSigningKeyOutsideDevelopment_StopsStartup()
    {
        Exception error = await StartExpectingFailureAsync(new() { ["FreeSpace:SessionSigningKey"] = "" });
        Assert.Equal("SessionSigningKey", Expect<DomainValidationException>(error).ParameterName);
    }

    [Fact]
    public async Task Failure_UnusablePublicBaseUrl_StopsStartupInsteadOfBreakingTheFirstRoom()
    {
        Exception error = await StartExpectingFailureAsync(new() { ["FreeSpace:PublicBaseUrl"] = "freespace.college.edu" });
        Assert.Equal("PublicBaseUrl", Expect<DomainValidationException>(error).ParameterName);
    }

    [Fact]
    public async Task Failure_UnknownTimeZone_StopsStartupInsteadOfBreakingTheFirstReport()
    {
        Exception error = await StartExpectingFailureAsync(new() { ["FreeSpace:TimeZoneId"] = "Mars/Olympus_Mons" });
        Assert.Equal("TimeZoneId", Expect<DomainValidationException>(error).ParameterName);
    }

    [Fact]
    public async Task Failure_UnreachableDatabase_StopsStartupQuicklyRatherThanHanging()
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        Exception error = await StartExpectingFailureAsync(new() { ["FreeSpace:ConnectionString"] = "Host=127.0.0.1;Port=1;Database=nothing;Username=nobody;Password=nothing" });
        elapsed.Stop();
        Assert.NotNull(error);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Failure_WeakBootstrapPassword_StopsStartupAndLeavesNoAccount()
    {
        Exception error = await StartExpectingFailureAsync(new() { ["FreeSpace:Bootstrap:AdminPassword"] = "short" });
        Expect<DomainValidationException>(error);
    }
}

public sealed class HealthTests : ServerTestBase
{
    [Fact]
    public async Task Health_Anonymous_Returns200WithOkStatus()
    {
        ApiResponse response = await Anonymous().GetAsync("/api/health");
        Assert.Equal(200, response.Code);
        HealthDto health = response.As<HealthDto>();
        Assert.Equal("ok", health.Status);
        Assert.Equal("ok", health.Database);
    }

    [Fact]
    public async Task Health_Response_IsNotCacheable() => Assert.Equal("no-store", (await Anonymous().GetAsync("/api/health")).Header("Cache-Control"));

    [Fact]
    public async Task Health_Body_RevealsNothingBeyondTwoStatusFields()
    {
        string[] names = (await Anonymous().GetAsync("/api/health")).Json.EnumerateObject().Select(property => property.Name).Order().ToArray();
        Assert.Equal(["database", "status"], names);
    }

    [Fact]
    public async Task Health_PostInsteadOfGet_Returns405AsProblemJson()
    {
        ApiResponse response = await Anonymous().PostAsync("/api/health");
        Assert.Equal(405, response.Code);
        Assert.True(response.IsProblem);
    }

    [Fact]
    public async Task Health_AfterTheDatabaseKilledEveryConnection_RecoversWithoutARestart()
    {
        ApiClient client = Anonymous();
        Assert.Equal(200, (await client.GetAsync("/api/health")).Code);
        await Server.TerminateDatabaseConnectionsAsync();
        List<int> codes = [];
        for (int attempt = 0; attempt < 4; attempt++) codes.Add((await client.GetAsync("/api/health")).Code);
        string observed = string.Join(", ", codes);
        Assert.True(codes[^1] == 200, $"The pool must discard dead connections; observed: {observed}");
        Assert.True(codes.All(code => code is 200 or 503), $"A failure must be a 503, never a 500; observed: {observed}");
    }

    [Fact]
    public async Task Health_RepeatedDatabaseRestarts_NeverProduceAServerError_OnlyUnavailable()
    {
        ApiClient client = Anonymous();
        List<int> codes = [];
        for (int cycle = 0; cycle < 15; cycle++)
        {
            await client.GetAsync("/api/health");                                  // make sure a pooled connection exists
            await Server.TerminateDatabaseConnectionsAsync();
            codes.Add((await client.GetAsync("/api/health")).Code);                // the first request after the kill meets a dead connection
        }
        string observed = string.Join(", ", codes);
        Assert.True(codes.All(code => code is 200 or 503), $"A lost connection must be reported as 503, never 500; observed: {observed}");
        Assert.Equal(200, (await client.GetAsync("/api/health")).Code);
    }

    [Fact]
    public async Task Health_AfterTheDatabaseKilledEveryConnection_AuthenticatedRequestsAlsoRecover()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(200, (await admin.GetAsync("/api/rooms")).Code);
        await Server.TerminateDatabaseConnectionsAsync();
        int last = 0;
        for (int attempt = 0; attempt < 4; attempt++) last = (await admin.GetAsync("/api/rooms")).Code;
        Assert.Equal(200, last);
    }
}
