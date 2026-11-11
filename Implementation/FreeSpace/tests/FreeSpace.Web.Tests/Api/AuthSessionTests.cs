using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class AuthMeTests : ServerTestBase
{
    [Fact]
    public async Task Me_SignedIn_ReturnsTheUserAndTheSessionExpiry()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.GetAsync("/api/auth/me");
        Assert.Equal(200, response.Code);
        SessionDto session = response.As<SessionDto>();
        Assert.Equal(TestServer.AdminUsername, session.User.Username);
        Assert.True(session.ExpiresAt > Server.Clock.GetUtcNow());
    }

    [Fact]
    public async Task Me_WithoutACookie_Returns401AsProblemJson()
    {
        ApiResponse response = await Anonymous().GetAsync("/api/auth/me");
        Assert.Equal(401, response.Code);
        Assert.True(response.IsProblem);
    }

    [Fact]
    public async Task Me_TamperedToken_Returns401()
    {
        ApiClient admin = await AdminAsync();
        string token = admin.SessionCookie!;
        ApiClient attacker = Anonymous();
        attacker.SetSessionCookie(token[..^1] + (token[^1] == 'A' ? 'B' : 'A'));
        Assert.Equal(401, (await attacker.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Me_GarbageCookie_Returns401()
    {
        ApiClient client = Anonymous();
        client.SetSessionCookie("not-a-token");
        Assert.Equal(401, (await client.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Me_AfterTheSessionLifetime_Returns401()
    {
        ApiClient admin = await AdminAsync();
        Server.Clock.Advance(TimeSpan.FromHours(8) + TimeSpan.FromSeconds(1));
        Assert.Equal(401, (await admin.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Me_JustBeforeExpiry_StillWorks()
    {
        ApiClient admin = await AdminAsync();
        Server.Clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(5));
        Assert.Equal(200, (await admin.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Me_AccountDeactivatedAfterSignIn_Returns401()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient session, UserDto user) = await NewInstructorSessionAsync(admin);
        Assert.Equal(200, (await session.GetAsync("/api/auth/me")).Code);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/users/{user.Id}")).Code);
        Assert.Equal(401, (await session.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Me_Rejection_TellsTheBrowserToDropTheCookie()
    {
        ApiClient client = Anonymous();
        client.SetSessionCookie("stale-token");
        ApiResponse response = await client.GetAsync("/api/auth/me");
        string cleared = Assert.Single(response.SetCookies);
        Assert.Contains("fs_session=;", cleared.Replace(" ", string.Empty) + ";");
        Assert.Contains("expires=", cleared.ToLowerInvariant());
    }
}

public sealed class AuthLogoutTests : ServerTestBase
{
    [Fact]
    public async Task Logout_ClearsTheCookieAndReturns204()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/auth/logout");
        Assert.Equal(204, response.Code);
        Assert.Contains("expires=", Assert.Single(response.SetCookies).ToLowerInvariant());
    }

    [Fact]
    public async Task Logout_RevokesTheTokenOnTheServerNotJustInTheBrowser()
    {
        ApiClient admin = await AdminAsync();
        string stolenCopy = admin.SessionCookie!;
        await admin.PostAsync("/api/auth/logout");
        ApiClient replay = Anonymous();
        replay.SetSessionCookie(stolenCopy);
        Assert.Equal(401, (await replay.GetAsync("/api/auth/me")).Code);
    }

    [Fact] public async Task Logout_WithoutASession_StillSucceeds() => Assert.Equal(204, (await Anonymous().PostAsync("/api/auth/logout")).Code);

    [Fact]
    public async Task Logout_WithAGarbageCookie_StillSucceeds()
    {
        ApiClient client = Anonymous();
        client.SetSessionCookie("garbage");
        Assert.Equal(204, (await client.PostAsync("/api/auth/logout")).Code);
    }

    [Fact] public async Task Logout_WithoutTheAntiForgeryHeader_Returns403() => Assert.Equal(403, (await Anonymous(sendCsrfHeader: false).PostAsync("/api/auth/logout")).Code);

    [Fact]
    public async Task Logout_OnlyEndsTheSessionItWasCalledFor()
    {
        ApiClient first = await AdminAsync();
        ApiClient second = await AdminAsync();
        await first.PostAsync("/api/auth/logout");
        Assert.Equal(200, (await second.GetAsync("/api/auth/me")).Code);
    }
}

public sealed class AuthChangePasswordTests : ServerTestBase
{
    private const string NewPassword = "Brand-New-Pass-2!";

    [Fact]
    public async Task ChangePassword_Success_SwitchesToTheNewPassword()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient session, UserDto user) = await NewInstructorSessionAsync(admin);
        Assert.Equal(204, (await session.PostAsync("/api/auth/change-password", new ChangePasswordRequest(TestServer.DefaultPassword, NewPassword))).Code);
        Assert.Equal(401, (await Anonymous().LoginAsync(user.Username, TestServer.DefaultPassword)).Code);
        Assert.Equal(200, (await Anonymous().LoginAsync(user.Username, NewPassword)).Code);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_IsAFieldErrorNotAnExpiredSession()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/auth/change-password", new ChangePasswordRequest("wrong-current", NewPassword));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty("currentPassword", out _));
        Assert.Equal(200, (await admin.GetAsync("/api/auth/me")).Code);        // the session is untouched
    }

    [Fact]
    public async Task ChangePassword_SameAsCurrent_IsRejected()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/auth/change-password", new ChangePasswordRequest(TestServer.AdminPassword, TestServer.AdminPassword));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty("newPassword", out _));
    }

    [Fact]
    public async Task ChangePassword_TooShortNewPassword_IsRejected()
        => Assert.Equal(400, (await (await AdminAsync()).PostAsync("/api/auth/change-password", new ChangePasswordRequest(TestServer.AdminPassword, "short"))).Code);

    [Fact]
    public async Task ChangePassword_SignsEveryOtherSessionOutToo()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        ApiClient phone = await SignedInAsync(user.Username);
        ApiClient laptop = await SignedInAsync(user.Username);
        await laptop.PostAsync("/api/auth/change-password", new ChangePasswordRequest(TestServer.DefaultPassword, NewPassword));
        Assert.Equal(401, (await phone.GetAsync("/api/auth/me")).Code);
        Assert.Equal(401, (await laptop.GetAsync("/api/auth/me")).Code);
    }

    [Fact] public async Task ChangePassword_WithoutASession_Returns401() => Assert.Equal(401, (await Anonymous().PostAsync("/api/auth/change-password", new ChangePasswordRequest("a", "b"))).Code);

    [Fact]
    public async Task ChangePassword_MissingBody_Returns400()
        => Assert.Equal(400, (await (await AdminAsync()).PostRawAsync("/api/auth/change-password", string.Empty)).Code);
}
