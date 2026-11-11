using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Security;

/// <summary>Shared helpers: sign in "from" a chosen client address by sending X-Forwarded-For.</summary>
internal static class ForwardedLogin
{
    public static Task<ApiResponse> FromAsync(ApiClient client, string address, string username, string password)
        => client.PostAsync("/api/auth/login", new LoginRequest(username, password), request => request.Headers.Add("X-Forwarded-For", address));
}

/// <summary>
/// OWASP A07 / A06 (F-04): a lockout keyed by username alone lets anybody lock a real user out of their own account with five
/// bad guesses. Behind a trusted proxy the lock is now scoped to client address + username, with a high account-wide ceiling.
/// </summary>
public sealed class LoginClientLockoutTests : ServerTestBase
{
    private const string AttackerAddress = "203.0.113.50";
    private const string VictimAddress = "198.51.100.7";

    protected override Dictionary<string, string?>? Overrides => new()
    {
        ["FreeSpace:TrustForwardedHeaders"] = "true",
        ["FreeSpace:AccountLockoutFailures"] = "10",
    };

    private async Task FailAsync(string address, int times, string username = TestServer.AdminUsername)
    {
        for (int attempt = 0; attempt < times; attempt++)
            Assert.Equal(401, (await ForwardedLogin.FromAsync(Anonymous(), address, username, "wrong-guess-" + attempt)).Code);
    }

    [Fact]
    public async Task Login_AttackerLockedOut_VictimOnAnotherAddressStillSignsIn()
    {
        await FailAsync(AttackerAddress, 5);
        Assert.Equal(429, (await ForwardedLogin.FromAsync(Anonymous(), AttackerAddress, TestServer.AdminUsername, "one-more-guess")).Code);
        Assert.Equal(200, (await ForwardedLogin.FromAsync(Anonymous(), VictimAddress, TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Login_LockedAddress_IsRefusedEvenWithTheRightPassword()
    {
        await FailAsync(AttackerAddress, 5);
        ApiResponse refused = await ForwardedLogin.FromAsync(Anonymous(), AttackerAddress, TestServer.AdminUsername, TestServer.AdminPassword);
        Assert.Equal(429, refused.Code);
        Assert.True(int.Parse(refused.Header("Retry-After")!) > 0);
    }

    [Fact]
    public async Task Login_LockedAddress_StillSignsInToADifferentAccount()
    {
        ApiClient admin = await AdminAsync();
        UserDto other = await Scenario.CreateInstructorAsync(admin);
        await FailAsync(AttackerAddress, 5);
        Assert.Equal(200, (await ForwardedLogin.FromAsync(Anonymous(), AttackerAddress, other.Username, TestServer.DefaultPassword)).Code);
    }

    [Fact]
    public async Task Login_ClientLock_ExpiresAfterFifteenMinutes()
    {
        await FailAsync(AttackerAddress, 5);
        Server.Clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(429, (await ForwardedLogin.FromAsync(Anonymous(), AttackerAddress, TestServer.AdminUsername, TestServer.AdminPassword)).Code);
        Server.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(200, (await ForwardedLogin.FromAsync(Anonymous(), AttackerAddress, TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Login_DistributedGuessing_HitsTheAccountWideCeilingForEveryone()
    {
        for (int bot = 0; bot < 10; bot++) await FailAsync($"192.0.2.{bot + 1}", 1);
        ApiResponse victim = await ForwardedLogin.FromAsync(Anonymous(), VictimAddress, TestServer.AdminUsername, TestServer.AdminPassword);
        Assert.Equal(429, victim.Code);
        Assert.True(int.Parse(victim.Header("Retry-After")!) is > 0 and <= 300);
    }

    [Fact]
    public async Task Login_AccountWideLock_IsShortAndThenLiftsForTheRealUser()
    {
        for (int bot = 0; bot < 10; bot++) await FailAsync($"192.0.2.{bot + 1}", 1);
        Server.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(200, (await ForwardedLogin.FromAsync(Anonymous(), VictimAddress, TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Login_FewerFailuresThanTheCeiling_DoNotLockAnyone()
    {
        for (int bot = 0; bot < 9; bot++) await FailAsync($"192.0.2.{bot + 1}", 1);
        Assert.Equal(200, (await ForwardedLogin.FromAsync(Anonymous(), VictimAddress, TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Login_VictimsSuccessfulSignIn_DoesNotEraseTheAttackersAccountWideTally()
    {
        for (int bot = 0; bot < 9; bot++) await FailAsync($"192.0.2.{bot + 1}", 1);
        Assert.Equal(200, (await ForwardedLogin.FromAsync(Anonymous(), VictimAddress, TestServer.AdminUsername, TestServer.AdminPassword)).Code);
        await FailAsync("192.0.2.200", 1);
        Assert.Equal(429, (await ForwardedLogin.FromAsync(Anonymous(), VictimAddress, TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Login_MalformedForwardedFor_IsIgnoredInsteadOfBreakingSignIn()
    {
        ApiResponse response = await ForwardedLogin.FromAsync(Anonymous(), "not-an-address", TestServer.AdminUsername, TestServer.AdminPassword);
        Assert.Equal(200, response.Code);
    }
}

/// <summary>Without TrustForwardedHeaders a client controls X-Forwarded-For, so it must never decide which bucket it is counted in.</summary>
public sealed class LoginSpoofedAddressTests : ServerTestBase
{
    [Fact]
    public async Task Login_RotatingForwardedForValues_CannotEvadeTheLockout()
    {
        for (int attempt = 0; attempt < 5; attempt++)
            Assert.Equal(401, (await ForwardedLogin.FromAsync(Anonymous(), $"203.0.113.{attempt + 1}", TestServer.AdminUsername, "wrong-guess-" + attempt)).Code);
        Assert.Equal(429, (await ForwardedLogin.FromAsync(Anonymous(), "203.0.113.99", TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Login_LockedPeer_IsNotFreedByClaimingAnotherAddress()
    {
        for (int attempt = 0; attempt < 5; attempt++) await ForwardedLogin.FromAsync(Anonymous(), "203.0.113.1", TestServer.AdminUsername, "wrong-guess-" + attempt);
        Assert.Equal(429, (await Anonymous().LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Login_ValidCredentialsWithAForwardedForHeader_StillSignInNormally()
        => Assert.Equal(200, (await ForwardedLogin.FromAsync(Anonymous(), "203.0.113.5", TestServer.AdminUsername, TestServer.AdminPassword)).Code);

    [Fact]
    public async Task Login_GarbageForwardedFor_Returns401NotAServerError()
    {
        ApiResponse response = await ForwardedLogin.FromAsync(Anonymous(), "<script>alert(1)</script>", TestServer.AdminUsername, "wrong-guess");
        Assert.Equal(401, response.Code);
    }

    [Fact]
    public async Task Login_FailuresOnOneAccount_DoNotLockAnotherForTheSamePeer()
    {
        ApiClient admin = await AdminAsync();
        UserDto other = await Scenario.CreateInstructorAsync(admin);
        for (int attempt = 0; attempt < 5; attempt++) await Anonymous().LoginAsync(TestServer.AdminUsername, "wrong-guess-" + attempt);
        Assert.Equal(200, (await Anonymous().LoginAsync(other.Username, TestServer.DefaultPassword)).Code);
    }
}
