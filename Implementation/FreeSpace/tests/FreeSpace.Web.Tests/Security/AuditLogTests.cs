using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Security;
using FreeSpace.Web.Tests.Support;
using Microsoft.Extensions.Logging;

namespace FreeSpace.Web.Tests.Security;

/// <summary>Anything an attacker controls and that reaches a log line must not be able to start a new line or hide text (OWASP A09, CWE-117).</summary>
public sealed class AuditLogSanitizeTests
{
    [Fact] public void Sanitize_Null_IsEmpty() => Assert.Equal(string.Empty, AuditLog.Sanitize(null));

    [Fact] public void Sanitize_OrdinaryName_IsUnchanged() => Assert.Equal("dr.hana-01", AuditLog.Sanitize("dr.hana-01"));

    [Theory]
    [InlineData("a\nb", "a?b")]
    [InlineData("a\r\nb", "a??b")]
    [InlineData("a\u001b[31mb", "a?[31mb")]
    [InlineData("a\u2028b", "a?b")]
    [InlineData("a\u202eb", "a?b")]
    public void Sanitize_ControlAndInvisibleCharacters_AreReplaced(string input, string expected) => Assert.Equal(expected, AuditLog.Sanitize(input));

    [Fact] public void Sanitize_ArabicName_IsUnchanged() => Assert.Equal("د.ليلى", AuditLog.Sanitize("د.ليلى"));

    [Fact]
    public void Sanitize_VeryLongValue_IsCutToSixtyFourCharactersPlusAMarker()
    {
        string cut = AuditLog.Sanitize(new string('x', 500));
        Assert.Equal(65, cut.Length);
        Assert.True(cut.EndsWith('…'));
    }
}

/// <summary>OWASP A09 (F-05): failed sign-ins, lockouts, denials and administrative changes must leave a trace, and secrets must never be in it.</summary>
public sealed class AuditLoggingTests : ServerTestBase
{
    protected override Dictionary<string, string?>? Overrides => new() { ["FreeSpace:TrustForwardedHeaders"] = "true" };

    private static Action<HttpRequestMessage> From(string address) => request => request.Headers.Add("X-Forwarded-For", address);

    private string AllLogText => string.Join('\n', Server.Logs.Records.Select(record => record.Message));

    [Fact]
    public async Task Login_WrongPassword_LogsAWarningWithUsernameAndAddressButNeverThePassword()
    {
        await ForwardedLogin.FromAsync(Anonymous(), "203.0.113.9", TestServer.AdminUsername, "Totally-Wrong-Secret-9");
        CapturedLog line = Assert.Single(Server.Logs.Audit);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Contains(TestServer.AdminUsername, line.Message);
        Assert.Contains("203.0.113.9", line.Message);
        Assert.DoesNotContain("Totally-Wrong-Secret-9", AllLogText);
    }

    [Fact]
    public async Task Login_Success_LogsInformationWithTheUserIdAndAddress()
    {
        ApiResponse response = await ForwardedLogin.FromAsync(Anonymous(), "198.51.100.4", TestServer.AdminUsername, TestServer.AdminPassword);
        Guid adminId = response.As<SessionDto>().User.Id;
        CapturedLog line = Assert.Single(Server.Logs.Audit);
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Contains(adminId.ToString(), line.Message);
        Assert.Contains("198.51.100.4", line.Message);
    }

    [Fact]
    public async Task Login_LockedOutAttempt_LogsAWarningNamingTheLockout()
    {
        for (int attempt = 0; attempt < 5; attempt++) await ForwardedLogin.FromAsync(Anonymous(), "203.0.113.9", TestServer.AdminUsername, "wrong-guess-" + attempt);
        Assert.Equal(429, (await ForwardedLogin.FromAsync(Anonymous(), "203.0.113.9", TestServer.AdminUsername, TestServer.AdminPassword)).Code);
        CapturedLog refused = Server.Logs.Audit[^1];
        Assert.Equal(LogLevel.Warning, refused.Level);
        Assert.Contains("locked", refused.Message.ToLowerInvariant());
        Assert.Contains(TestServer.AdminUsername, refused.Message);
    }

    [Fact]
    public async Task Login_UsernameWithLineBreaks_CannotForgeALogLine()
    {
        await Anonymous().LoginAsync("admin\n2026-01-01 AUDIT Sign-in succeeded for user 00000000\r\nroot", "wrong-guess-1");
        CapturedLog line = Assert.Single(Server.Logs.Audit);
        Assert.False(line.Message.Contains('\n'));
        Assert.False(line.Message.Contains('\r'));
    }

    [Fact]
    public async Task Login_NoLogLineEverContainsAPasswordOrSessionToken()
    {
        await Anonymous().LoginAsync(TestServer.AdminUsername, "Leaky-Guess-Password-7");
        ApiClient admin = await AdminAsync();
        string token = admin.SessionCookie!;
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        ApiClient instructor = await SignedInAsync(user.Username);
        string instructorToken = instructor.SessionCookie!;
        await instructor.PostAsync("/api/auth/change-password", new ChangePasswordRequest(TestServer.DefaultPassword, "Brand-New-Password-4!"));
        string logs = AllLogText;
        foreach (string secret in new[] { "Leaky-Guess-Password-7", TestServer.AdminPassword, TestServer.DefaultPassword, "Brand-New-Password-4!", token, instructorToken })
            Assert.DoesNotContain(secret, logs);
    }

    [Fact]
    public async Task Request_Forbidden_LogsAWarningWithRouteStatusUserAndAddress()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        ApiClient instructor = await SignedInAsync(user.Username);
        Assert.Equal(403, (await instructor.GetAsync("/api/users", From("203.0.113.77"))).Code);
        CapturedLog line = Server.Logs.Audit.Last(record => record.Level == LogLevel.Warning);
        Assert.Contains("/api/users", line.Message);
        Assert.Contains("403", line.Message);
        Assert.Contains(user.Id.ToString(), line.Message);
        Assert.Contains("203.0.113.77", line.Message);
    }

    [Fact]
    public async Task Request_SuccessfulChange_LogsWhoChangedWhat()
    {
        ApiClient admin = await AdminAsync();
        Guid adminId = (await admin.GetAsync("/api/auth/me")).As<SessionDto>().User.Id;
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/users/{user.Id}")).Code);
        CapturedLog line = Server.Logs.Audit.Last();
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Contains("DELETE", line.Message);
        Assert.Contains("/api/users/{id", line.Message);
        Assert.Contains(adminId.ToString(), line.Message);
        Assert.Contains(user.Id.ToString(), line.Message);
    }

    [Fact]
    public async Task Request_MissingCsrfHeader_LogsAWarning()
    {
        ApiResponse response = await Anonymous(sendCsrfHeader: false).PostAsync("/api/auth/logout");
        Assert.Equal(403, response.Code);
        CapturedLog line = Assert.Single(Server.Logs.Audit);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Contains("/api/auth/logout", line.Message);
    }

    [Fact]
    public async Task Request_PlainReads_WriteNoAuditLines()
    {
        ApiClient admin = await AdminAsync();
        int before = Server.Logs.Audit.Count;
        foreach (string path in new[] { "/api/users", "/api/rooms", "/api/health", "/api/auth/me" })
            Assert.Equal(200, (await admin.GetAsync(path)).Code);
        Assert.Equal(before, Server.Logs.Audit.Count);
    }

    [Fact]
    public async Task Request_InvalidSession_IsLoggedAsInformationNotAWarning()
    {
        ApiClient client = Anonymous();
        client.SetSessionCookie("garbage.token");
        Assert.Equal(401, (await client.GetAsync("/api/auth/me")).Code);
        CapturedLog line = Assert.Single(Server.Logs.Audit);
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Contains("401", line.Message);
    }
}
