using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Application.Security;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Auth;

/// <summary>
/// OWASP A07: a lockout keyed by username alone lets anybody who knows a username (the administrator's is "admin") lock that person out
/// with a handful of wrong passwords, forever. Failures are now counted per client address and username, so an attacker only locks
/// themselves out, and a much higher account-wide ceiling still stops a distributed guessing campaign.
/// </summary>
public sealed class AuthServiceClientLockoutTests
{
    private const string Victim = "admin.root";
    private const string AttackerAddress = "203.0.113.7";
    private const string VictimAddress = "198.51.100.20";

    private readonly TestWorld _world = new();
    private readonly AuthService _auth;

    public AuthServiceClientLockoutTests()
    {
        InMemoryLoginThrottle perClient = new(_world.Clock, new LoginThrottleOptions(MaximumFailures: 3, LockDuration: TimeSpan.FromMinutes(15)));
        InMemoryLoginThrottle perAccount = new(_world.Clock, new LoginThrottleOptions(MaximumFailures: 6, LockDuration: TimeSpan.FromMinutes(5)));
        _auth = new AuthService(_world.Users, _world.Tokens, _world.Revocations, perClient, _world.Clock, new AuthOptions(PasswordIterations: TestWorld.FastIterations), perAccount);
    }

    private async Task FailAsync(string address, int times, string username = Victim)
    {
        for (int attempt = 0; attempt < times; attempt++)
            await Assert.ThrowsAsync<AuthenticationFailedException>(() => _auth.LoginAsync(username, "wrong-password", address, CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_AnAttackerWhoLockedThemselvesOut_DoesNotLockTheRealUser()
    {
        await FailAsync(AttackerAddress, 3);
        await Assert.ThrowsAsync<TooManyAttemptsException>(() => _auth.LoginAsync(Victim, "wrong-password", AttackerAddress, CancellationToken.None));

        LoginResult login = await _auth.LoginAsync(Victim, TestWorld.AdminPassword, VictimAddress, CancellationToken.None);
        Assert.Equal(_world.Admin.Id, login.User.Id);
    }

    [Fact]
    public async Task LoginAsync_ALockedClient_IsRefusedEvenWithTheCorrectPassword()
    {
        await FailAsync(AttackerAddress, 3);
        await Assert.ThrowsAsync<TooManyAttemptsException>(() => _auth.LoginAsync(Victim, TestWorld.AdminPassword, AttackerAddress, CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_TheLockedClientIsFreeAgainAfterTheLockDuration()
    {
        await FailAsync(AttackerAddress, 3);
        _world.Clock.Advance(TimeSpan.FromMinutes(16));
        LoginResult login = await _auth.LoginAsync(Victim, TestWorld.AdminPassword, AttackerAddress, CancellationToken.None);
        Assert.NotNull(login.Token);
    }

    [Fact]
    public async Task LoginAsync_FailuresForOneUsernameDoNotLockTheSameClientOutOfAnotherAccount()
    {
        _world.AddInstructor("dr.other");
        await FailAsync(AttackerAddress, 3);
        LoginResult login = await _auth.LoginAsync("dr.other", TestWorld.InstructorPassword, AttackerAddress, CancellationToken.None);
        Assert.Equal("dr.other", login.User.Username);
    }

    [Fact]
    public async Task LoginAsync_AnUnknownUsernameIsTrackedPerClientExactlyLikeARealOne()
    {
        await FailAsync(AttackerAddress, 3, "no.such.user");
        await Assert.ThrowsAsync<TooManyAttemptsException>(() => _auth.LoginAsync("no.such.user", "wrong-password", AttackerAddress, CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_TheUsernameInADifferentCaseSharesTheSameBucket()
    {
        await FailAsync(AttackerAddress, 2, "ADMIN.ROOT");
        await FailAsync(AttackerAddress, 1, "Admin.Root");
        await Assert.ThrowsAsync<TooManyAttemptsException>(() => _auth.LoginAsync(Victim, "wrong-password", AttackerAddress, CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_ManyClientsEachBelowTheirLimit_TripTheAccountWideCeilingAndLockEveryone()
    {
        for (int client = 1; client <= 3; client++) await FailAsync($"192.0.2.{client}", 2);   // six failures in total, none locked individually
        TooManyAttemptsException locked = await Assert.ThrowsAsync<TooManyAttemptsException>(() => _auth.LoginAsync(Victim, TestWorld.AdminPassword, VictimAddress, CancellationToken.None));
        Assert.True(locked.RetryAfter <= TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task LoginAsync_TheAccountWideLockIsShortAndExpires()
    {
        for (int client = 1; client <= 3; client++) await FailAsync($"192.0.2.{client}", 2);
        _world.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.NotNull((await _auth.LoginAsync(Victim, TestWorld.AdminPassword, VictimAddress, CancellationToken.None)).Token);
    }

    [Fact]
    public async Task LoginAsync_ASuccessfulSignInDoesNotWipeTheAccountWideFailureCount()
    {
        for (int client = 1; client <= 2; client++) await FailAsync($"192.0.2.{client}", 2);     // four failures
        await _auth.LoginAsync(Victim, TestWorld.AdminPassword, VictimAddress, CancellationToken.None);
        await FailAsync("192.0.2.3", 2);                                                          // six in total: ceiling reached
        await Assert.ThrowsAsync<TooManyAttemptsException>(() => _auth.LoginAsync(Victim, TestWorld.AdminPassword, "192.0.2.99", CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_WithoutAClientAddress_FallsBackToLockingTheUsernameAsBefore()
    {
        for (int attempt = 0; attempt < 3; attempt++)
            await Assert.ThrowsAsync<AuthenticationFailedException>(() => _auth.LoginAsync(Victim, "wrong-password", CancellationToken.None));
        await Assert.ThrowsAsync<TooManyAttemptsException>(() => _auth.LoginAsync(Victim, TestWorld.AdminPassword, CancellationToken.None));
    }
}
