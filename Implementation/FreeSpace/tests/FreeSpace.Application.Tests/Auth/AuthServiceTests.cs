using System.Security.Cryptography;
using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Application.Security;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Auth;

public sealed class AuthServiceTests
{
    private readonly TestWorld _world = new();

    private AuthService CreateWith(AuthOptions options) => new(_world.Users, _world.Tokens, _world.Revocations, _world.Throttle, _world.Clock, options);

    // ---- Constructor ----
    [Fact] public void Constructor_DefaultOptions_AreEightHoursAndSixHundredThousandIterations() { AuthOptions options = new(); Assert.Equal(TimeSpan.FromHours(8), options.EffectiveTokenLifetime); Assert.Equal(600_000, options.PasswordIterations); }
    [Fact] public void Constructor_IterationsBelowTheMinimum_Throws() => Assert.Equal("options", TestData.ValidationParameter(() => CreateWith(new AuthOptions(PasswordIterations: PasswordHash.MinimumIterations - 1))));
    [Fact] public void Constructor_ZeroLifetime_Throws() => Assert.Equal("options", TestData.ValidationParameter(() => CreateWith(new AuthOptions(TimeSpan.Zero))));
    [Fact] public void Constructor_NegativeLifetime_Throws() => Assert.Equal("options", TestData.ValidationParameter(() => CreateWith(new AuthOptions(TimeSpan.FromMinutes(-1)))));
    [Fact] public void Constructor_LifetimeAboveTwentyFourHours_Throws() => Assert.Equal("options", TestData.ValidationParameter(() => CreateWith(new AuthOptions(TimeSpan.FromHours(24) + TimeSpan.FromMilliseconds(1)))));
    [Fact] public void Constructor_LifetimeOfExactlyTwentyFourHours_IsAccepted() => Assert.NotNull(CreateWith(new AuthOptions(TimeSpan.FromHours(24))));

    // ---- Logout ----
    [Fact]
    public async Task Logout_ValidToken_MakesAuthenticateFail()
    {
        LoginResult login = await _world.LoginAsAdminAsync();
        _world.Auth.Logout(login.Token);
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(login.Token, CancellationToken.None));
    }

    [Fact]
    public async Task Logout_CalledTwice_IsIdempotent()
    {
        LoginResult login = await _world.LoginAsAdminAsync();
        _world.Auth.Logout(login.Token);
        _world.Auth.Logout(login.Token);
        Assert.Equal(1, _world.Revocations.TrackedTokenCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    public void Logout_UnusableToken_IsIgnoredWithoutThrowing(string? token)
    {
        _world.Auth.Logout(token);
        Assert.Equal(0, _world.Revocations.TrackedTokenCount);
    }

    [Fact]
    public async Task Logout_ExpiredToken_IsIgnoredSoTheRevocationListCannotBeFlooded()
    {
        LoginResult login = await _world.LoginAsAdminAsync();
        _world.Clock.Advance(TimeSpan.FromHours(8));
        _world.Auth.Logout(login.Token);
        Assert.Equal(0, _world.Revocations.TrackedTokenCount);
    }

    [Fact]
    public async Task Logout_OneSession_LeavesTheSameUsersOtherSessionAlive()
    {
        LoginResult first = await _world.LoginAsAdminAsync();
        LoginResult second = await _world.LoginAsAdminAsync();
        _world.Auth.Logout(first.Token);
        AuthenticatedSession survivor = await _world.Auth.AuthenticateAsync(second.Token, CancellationToken.None);
        Assert.Equal(_world.Admin.Id, survivor.User.Id);
    }

    [Fact]
    public async Task Logout_TokenSignedByAnotherKey_IsIgnored()
    {
        HmacSessionTokenService foreign = new(Enumerable.Repeat((byte)7, 32).ToArray());
        _world.Auth.Logout(foreign.Issue(_world.Admin.Id, _world.Clock.GetUtcNow(), TimeSpan.FromHours(1)));
        Assert.Equal(0, _world.Revocations.TrackedTokenCount);
        await Task.CompletedTask;
    }

    // ---- AuthenticateAsync ----
    [Fact]
    public async Task AuthenticateAsync_ValidToken_ReturnsTheUserAndItsPermissionSnapshot()
    {
        LoginResult login = await _world.LoginAsAdminAsync();
        AuthenticatedSession session = await _world.Auth.AuthenticateAsync(login.Token, CancellationToken.None);
        Assert.Equal(_world.Admin.Id, session.User.Id);
        Assert.Equal(_world.Admin.Id, session.Actor.UserId);
        Assert.Equal(UserType.Admin, session.Actor.UserType);
        Assert.True(session.Actor.Has(PermissionCodes.ManageUsers));
        Assert.Equal(login.ExpiresAt, session.Claims.ExpiresAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    public async Task AuthenticateAsync_UnusableToken_Fails(string? token)
        => await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(token, CancellationToken.None));

    [Fact]
    public async Task AuthenticateAsync_OneMillisecondBeforeExpiry_StillWorks()
    {
        LoginResult login = await _world.LoginAsAdminAsync();
        _world.Clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromMilliseconds(1));
        Assert.NotNull(await _world.Auth.AuthenticateAsync(login.Token, CancellationToken.None));
    }

    [Fact]
    public async Task AuthenticateAsync_AtTheExpiryInstant_Fails()
    {
        LoginResult login = await _world.LoginAsAdminAsync();
        _world.Clock.Advance(TimeSpan.FromHours(8));
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(login.Token, CancellationToken.None));
    }

    [Fact]
    public async Task AuthenticateAsync_UserDeactivatedAfterLogin_Fails()
    {
        Instructor instructor = _world.AddInstructor();
        LoginResult login = await _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None);
        User stored = (await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!;
        stored.Deactivate();
        await _world.Users.UpdateAsync(stored, CancellationToken.None);
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(login.Token, CancellationToken.None));
    }

    [Fact]
    public async Task AuthenticateAsync_ValidSignatureForAnUnknownUser_Fails()
    {
        string token = _world.Tokens.Issue(Guid.CreateVersion7(), _world.Clock.GetUtcNow(), TimeSpan.FromHours(1));
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(token, CancellationToken.None));
    }

    [Fact]
    public async Task AuthenticateAsync_PermissionsRevokedAfterLogin_AreReflectedImmediately()
    {
        Instructor instructor = _world.AddInstructor();
        LoginResult login = await _world.Auth.LoginAsync(instructor.Username, TestWorld.InstructorPassword, CancellationToken.None);
        User stored = (await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!;
        stored.SetPermissions([]);
        await _world.Users.UpdateAsync(stored, CancellationToken.None);
        AuthenticatedSession session = await _world.Auth.AuthenticateAsync(login.Token, CancellationToken.None);
        Assert.Empty(session.Actor.Permissions);
    }

    [Fact]
    public async Task AuthenticateAsync_TokenSignedByAnotherKey_Fails()
    {
        HmacSessionTokenService foreign = new(Enumerable.Repeat((byte)7, 32).ToArray());
        string token = foreign.Issue(_world.Admin.Id, _world.Clock.GetUtcNow(), TimeSpan.FromHours(1));
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.AuthenticateAsync(token, CancellationToken.None));
    }

    // ---- Authorize ----
    [Fact] public void Authorize_ActiveHolder_IsTrue() => Assert.True(_world.Auth.Authorize(_world.Admin, PermissionCodes.ManageUsers));
    [Fact] public void Authorize_ActiveUserWithoutTheCode_IsFalse() => Assert.False(_world.Auth.Authorize(_world.AddInstructor(), PermissionCodes.ManageUsers));
    [Fact]
    public void Authorize_InactiveHolder_IsFalse()
    {
        Admin admin = _world.AddAdmin("admin.second");
        admin.Deactivate();
        Assert.False(_world.Auth.Authorize(admin, PermissionCodes.ManageUsers));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("NO_SUCH_PERMISSION")]
    [InlineData("manage_users")]
    public void Authorize_MissingOrMiscasedCode_IsFalse(string? code) => Assert.False(_world.Auth.Authorize(_world.Admin, code));

    [Fact] public void Authorize_NullUser_Throws() => Assert.Equal("user", TestData.ValidationParameter(() => _world.Auth.Authorize(null!, PermissionCodes.ManageUsers)));

    // ---- ChangePasswordAsync ----
    [Fact]
    public async Task ChangePasswordAsync_CorrectCurrentPassword_ReplacesTheHash()
    {
        await _world.Auth.ChangePasswordAsync(_world.Admin.Id, TestWorld.AdminPassword, "Brand-New-Pass-9", CancellationToken.None);
        User stored = (await _world.Users.FindByIdAsync(_world.Admin.Id, CancellationToken.None))!;
        Assert.True(stored.VerifyPassword("Brand-New-Pass-9"));
        Assert.False(stored.VerifyPassword(TestWorld.AdminPassword));
    }

    [Theory]
    [InlineData("wrong-password")]
    [InlineData("")]
    [InlineData(null)]
    public async Task ChangePasswordAsync_WrongCurrentPassword_FailsAndKeepsTheHash(string? current)
    {
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => _world.Auth.ChangePasswordAsync(_world.Admin.Id, current, "Brand-New-Pass-9", CancellationToken.None));
        Assert.True((await _world.Users.FindByIdAsync(_world.Admin.Id, CancellationToken.None))!.VerifyPassword(TestWorld.AdminPassword));
    }

    [Fact] public async Task ChangePasswordAsync_NewEqualsCurrent_IsRejected() => Assert.Equal("newPassword", await TestData.ValidationParameterAsync(() => _world.Auth.ChangePasswordAsync(_world.Admin.Id, TestWorld.AdminPassword, TestWorld.AdminPassword, CancellationToken.None)));

    [Theory]
    [InlineData("")]
    [InlineData("1234567")]
    public async Task ChangePasswordAsync_NewPasswordTooShort_IsRejectedAndNothingChanges(string newPassword)
    {
        Assert.Equal("plainPassword", await TestData.ValidationParameterAsync(() => _world.Auth.ChangePasswordAsync(_world.Admin.Id, TestWorld.AdminPassword, newPassword, CancellationToken.None)));
        Assert.True((await _world.Users.FindByIdAsync(_world.Admin.Id, CancellationToken.None))!.VerifyPassword(TestWorld.AdminPassword));
    }

    [Fact] public async Task ChangePasswordAsync_NewPasswordOfExactlyOneHundredTwentyEightCharacters_IsAccepted() => await _world.Auth.ChangePasswordAsync(_world.Admin.Id, TestWorld.AdminPassword, new string('p', 128), CancellationToken.None);
    [Fact] public async Task ChangePasswordAsync_NewPasswordOfOneHundredTwentyNineCharacters_IsRejected() => Assert.Equal("plainPassword", await TestData.ValidationParameterAsync(() => _world.Auth.ChangePasswordAsync(_world.Admin.Id, TestWorld.AdminPassword, new string('p', 129), CancellationToken.None)));
    [Fact] public async Task ChangePasswordAsync_UnknownUser_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.Auth.ChangePasswordAsync(Guid.CreateVersion7(), TestWorld.AdminPassword, "Brand-New-Pass-9", CancellationToken.None));
}
