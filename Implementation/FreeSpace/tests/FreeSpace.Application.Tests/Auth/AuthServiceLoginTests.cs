using System.Security.Cryptography;
using System.Text;
using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Auth;

public sealed class AuthServiceLoginTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task LoginAsync_ValidCredentials_IssuesAnEightHourToken()
    {
        LoginResult login = await _world.LoginAsAdminAsync();
        Assert.Equal(_world.Admin.Id, login.User.Id);
        Assert.Equal(TestWorld.Start + TimeSpan.FromHours(8), login.ExpiresAt);
        Assert.Equal(login.ExpiresAt, _world.Tokens.Validate(login.Token, TestWorld.Start)!.ExpiresAt);
    }

    [Theory]
    [InlineData(null, "Admin-Pass-123")]
    [InlineData("", "Admin-Pass-123")]
    [InlineData("   ", "Admin-Pass-123")]
    [InlineData("admin.root", null)]
    [InlineData("admin.root", "")]
    public async Task LoginAsync_BlankInput_IsRejectedWithTheGenericMessage(string? username, string? password)
    {
        AuthenticationFailedException failure = await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync(username, password, CancellationToken.None));
        Assert.Equal("Invalid username or password.", failure.Message);
    }

    [Fact] public async Task LoginAsync_WrongPassword_IsRejected() => await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync("admin.root", "Admin-Pass-124", CancellationToken.None));

    [Fact]
    public async Task LoginAsync_UnknownUser_GetsTheSameMessageAsAWrongPassword()
    {
        AuthenticationFailedException unknown = await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync("ghost", "Admin-Pass-123", CancellationToken.None));
        AuthenticationFailedException wrong = await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync("admin.root", "nope-nope-nope", CancellationToken.None));
        Assert.Equal(wrong.Message, unknown.Message);
    }

    [Fact]
    public async Task LoginAsync_InactiveUserWithTheCorrectPassword_IsRejected()
    {
        Instructor instructor = _world.AddInstructor("dr.gone", isActive: false);
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_TwoLogins_ProduceDistinctTokens()
    {
        LoginResult first = await _world.LoginAsAdminAsync();
        LoginResult second = await _world.LoginAsAdminAsync();
        Assert.NotEqual(first.Token, second.Token);
    }

}

public sealed class AuthServiceLoginInputNormalisationTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task LoginAsync_UsernameIsTrimmedAndCaseInsensitive()
    {
        LoginResult login = await _world.Auth.LoginAsync("  ADMIN.Root  ", TestWorld.AdminPassword, CancellationToken.None);
        Assert.Equal(_world.Admin.Id, login.User.Id);
    }

    [Fact]
    public async Task LoginAsync_PasswordIsNotTrimmed()
        => await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync("admin.root", " " + TestWorld.AdminPassword, CancellationToken.None));

    [Fact]
    public async Task LoginAsync_UsernameLongerThanAnyRealOne_IsRejectedWithoutBeingRememberedByTheThrottle()
    {
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync(new string('u', 100_000), "Admin-Pass-123", CancellationToken.None));
        Assert.Equal(0, _world.Throttle.TrackedNameCount);
    }

    [Fact]
    public async Task LoginAsync_PasswordLongerThanThePolicyMaximum_IsRejectedWithoutHashingIt()
        => await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync("admin.root", new string('x', 10_000), CancellationToken.None));

    [Fact]
    public async Task LoginAsync_PrecomposedAndDecomposedPasswords_AreTheSamePassword()
    {
        if (!PasswordHash.IsUnicodeNormalizationAvailable) return; // host lacks ICU; the composition root refuses to start there
        Instructor instructor = _world.AddInstructor("dr.unicode");
        User stored = (await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!;
        stored.ChangePassword(PasswordHash.Create("café-password", TestWorld.FastIterations));
        await _world.Users.UpdateAsync(stored, CancellationToken.None);
        LoginResult login = await _world.Auth.LoginAsync("dr.unicode", "café-password", CancellationToken.None);
        Assert.Equal(instructor.Id, login.User.Id);
    }
}

public sealed class AuthServiceLoginSecurityTests
{
    private readonly TestWorld _world = new();

    private async Task FailAsync(string username, int times)
    {
        for (int attempt = 0; attempt < times; attempt++)
            await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync(username, "definitely-wrong", CancellationToken.None));
    }

    private AuthService WithIterations(int iterations) => new(_world.Users, _world.Tokens, _world.Revocations, _world.Throttle, _world.Clock, new AuthOptions(PasswordIterations: iterations));

    /// <summary>A stored hash for a password that today's policy would reject (shorter than eight characters).</summary>
    private static PasswordHash LegacyHash(string password, int iterations)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        return PasswordHash.Parse($"PBKDF2-SHA256${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
    }

    [Fact]
    public async Task LoginAsync_FiveWrongPasswords_LockTheAccountEvenAgainstTheCorrectPassword()
    {
        await FailAsync("admin.root", 5);
        TooManyAttemptsException locked = await Assert.ThrowsAsync<TooManyAttemptsException>(() => _world.Auth.LoginAsync("admin.root", TestWorld.AdminPassword, CancellationToken.None));
        Assert.Equal(TimeSpan.FromMinutes(15), locked.RetryAfter);
    }

    [Fact]
    public async Task LoginAsync_FourWrongPasswords_DoNotLock()
    {
        await FailAsync("admin.root", 4);
        Assert.NotNull(await _world.LoginAsAdminAsync());
    }

    [Fact]
    public async Task LoginAsync_UnknownNames_AreThrottledToo_SoLockoutDoesNotRevealWhichAccountsExist()
    {
        await FailAsync("ghost", 5);
        await Assert.ThrowsAsync<TooManyAttemptsException>(() => _world.Auth.LoginAsync("ghost", "anything-at-all", CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_SuccessResetsTheFailureCount()
    {
        await FailAsync("admin.root", 4);
        await _world.LoginAsAdminAsync();
        await FailAsync("admin.root", 4);
        Assert.NotNull(await _world.LoginAsAdminAsync());
    }

    [Fact]
    public async Task LoginAsync_AfterTheLockExpires_TheCorrectPasswordWorksAgain()
    {
        await FailAsync("admin.root", 5);
        _world.Clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        Assert.NotNull(await _world.LoginAsAdminAsync());
    }

    [Fact]
    public async Task LoginAsync_LockedAccount_DoesNotLockOtherAccounts()
    {
        await FailAsync("admin.root", 5);
        _world.AddInstructor("dr.other");
        Assert.NotNull(await _world.Auth.LoginAsync("dr.other", TestWorld.InstructorPassword, CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_InactiveAccount_CountsTowardsTheLock()
    {
        _world.AddInstructor("dr.gone", isActive: false);
        for (int attempt = 0; attempt < 5; attempt++)
            await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.LoginAsync("dr.gone", TestWorld.InstructorPassword, CancellationToken.None));
        await Assert.ThrowsAsync<TooManyAttemptsException>(() => _world.Auth.LoginAsync("dr.gone", TestWorld.InstructorPassword, CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_HashBelowTheTargetIterations_IsUpgradedOnSuccess()
    {
        AuthService stronger = WithIterations(2_000);
        await stronger.LoginAsync("admin.root", TestWorld.AdminPassword, CancellationToken.None);
        User stored = (await _world.Users.FindByIdAsync(_world.Admin.Id, CancellationToken.None))!;
        Assert.Equal(2_000, stored.PasswordHash.Iterations);
        Assert.True(stored.VerifyPassword(TestWorld.AdminPassword));
    }

    [Fact]
    public async Task LoginAsync_HashAlreadyAtTheTarget_IsNotRewritten()
    {
        int before = _world.Users.UpdateCount;
        await _world.LoginAsAdminAsync();
        Assert.Equal(before, _world.Users.UpdateCount);
    }

    [Fact]
    public async Task LoginAsync_LegacyShortPassword_StillLogsInAndKeepsItsOldHash()
    {
        Instructor instructor = _world.AddInstructor("dr.legacy");
        User stored = (await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!;
        stored.ChangePassword(LegacyHash("abc12", 1_000));
        await _world.Users.UpdateAsync(stored, CancellationToken.None);
        int updatesBefore = _world.Users.UpdateCount;

        LoginResult login = await WithIterations(2_000).LoginAsync("dr.legacy", "abc12", CancellationToken.None);

        Assert.Equal(instructor.Id, login.User.Id);
        Assert.Equal(1_000, (await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!.PasswordHash.Iterations);
        Assert.Equal(updatesBefore, _world.Users.UpdateCount);
    }
}
