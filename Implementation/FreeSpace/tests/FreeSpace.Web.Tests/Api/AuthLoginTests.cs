using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class AuthLoginTests : ServerTestBase
{
    [Fact]
    public async Task Login_ValidCredentials_ReturnsTheUserAndSetsAHardenedCookie()
    {
        ApiClient client = Anonymous();
        ApiResponse response = await client.LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword);
        Assert.Equal(200, response.Code);
        SessionDto session = response.As<SessionDto>();
        Assert.Equal(TestServer.AdminUsername, session.User.Username);
        Assert.True(session.User.Permissions.Count == 6);
        string cookie = Assert.Single(response.SetCookies);
        Assert.Contains("fs_session=", cookie);
        Assert.Contains("httponly", cookie.ToLowerInvariant());
        Assert.Contains("samesite=strict", cookie.ToLowerInvariant());
        Assert.Contains("path=/", cookie.ToLowerInvariant());
    }

    [Fact]
    public async Task Login_ResponseNeverContainsPasswordMaterial()
    {
        ApiResponse response = await Anonymous().LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword);
        string body = response.Body.ToLowerInvariant();
        Assert.False(body.Contains("passwordhash") || body.Contains("pbkdf2") || body.Contains(TestServer.AdminPassword.ToLowerInvariant()));
    }

    [Fact]
    public async Task Login_WrongPassword_Returns401WithAGenericMessage()
    {
        ApiResponse response = await Anonymous().LoginAsync(TestServer.AdminUsername, "not-the-password");
        Assert.Equal(401, response.Code);
        Assert.True(response.IsProblem);
        Assert.Equal("Invalid username or password.", response.ProblemDetail);
        Assert.Empty(response.SetCookies);
    }

    [Fact]
    public async Task Login_UnknownUser_IsIndistinguishableFromAWrongPassword()
    {
        ApiResponse unknown = await Anonymous().LoginAsync("nobody.here", "whatever-123");
        ApiResponse wrong = await Anonymous().LoginAsync(TestServer.AdminUsername, "whatever-123");
        Assert.Equal(wrong.Code, unknown.Code);
        Assert.Equal(wrong.ProblemDetail, unknown.ProblemDetail);
    }

    [Fact]
    public async Task Login_UsernameIsCaseInsensitive()
        => Assert.Equal(200, (await Anonymous().LoginAsync(TestServer.AdminUsername.ToUpperInvariant(), TestServer.AdminPassword)).Code);

    [Fact]
    public async Task Login_DeactivatedAccount_IsRejected()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/users/{user.Id}")).Code);
        Assert.Equal(401, (await Anonymous().LoginAsync(user.Username, TestServer.DefaultPassword)).Code);
    }

    [Fact]
    public async Task Login_BlankUsernames_Return401()
    {
        foreach (string username in new[] { "", "   " })
            Assert.Equal(401, (await Anonymous().LoginAsync(username, "something-long-1")).Code);
    }

    [Fact]
    public async Task Login_MissingBody_Returns400AsProblemJson()
    {
        ApiResponse response = await Anonymous().PostRawAsync("/api/auth/login", string.Empty);
        Assert.Equal(400, response.Code);
        Assert.True(response.IsProblem);
    }

    [Fact]
    public async Task Login_AbsurdlyLongUsername_Returns401WithoutCrashing()
        => Assert.Equal(401, (await Anonymous().LoginAsync(new string('a', 5000), "pw-pw-pw-123")).Code);

    [Fact]
    public async Task Login_FiveFailuresLockTheAccountEvenForTheRightPassword()
    {
        ApiClient client = Anonymous();
        for (int attempt = 0; attempt < 5; attempt++) Assert.Equal(401, (await client.LoginAsync(TestServer.AdminUsername, "wrong-" + attempt)).Code);
        ApiResponse locked = await client.LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword);
        Assert.Equal(429, locked.Code);
        Assert.True(int.Parse(locked.Header("Retry-After")!) > 0);
    }
}
