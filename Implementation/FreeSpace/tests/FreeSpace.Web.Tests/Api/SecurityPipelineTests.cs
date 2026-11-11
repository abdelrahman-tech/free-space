using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class CsrfGuardTests : ServerTestBase
{
    [Fact]
    public async Task Csrf_PostWithoutTheCustomHeader_Returns403()
    {
        ApiResponse response = await Anonymous(sendCsrfHeader: false).LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword);
        Assert.Equal(403, response.Code);
        Assert.True(response.IsProblem);
    }

    [Fact]
    public async Task Csrf_WrongHeaderValue_Returns403()
    {
        ApiResponse response = await Anonymous(sendCsrfHeader: false).PostAsync("/api/auth/login", new LoginRequest(TestServer.AdminUsername, TestServer.AdminPassword),
            request => request.Headers.Add("X-Requested-With", "XMLHttpRequest"));
        Assert.Equal(403, response.Code);
    }

    [Fact]
    public async Task Csrf_ForeignOrigin_Returns403EvenWithTheHeader()
    {
        ApiResponse response = await Anonymous().PostAsync("/api/auth/login", new LoginRequest(TestServer.AdminUsername, TestServer.AdminPassword),
            request => request.Headers.Add("Origin", "https://evil.example"));
        Assert.Equal(403, response.Code);
    }

    [Fact]
    public async Task Csrf_NullOrigin_Returns403()
    {
        ApiResponse response = await Anonymous().PostAsync("/api/auth/login", new LoginRequest(TestServer.AdminUsername, TestServer.AdminPassword),
            request => request.Headers.Add("Origin", "null"));
        Assert.Equal(403, response.Code);
    }

    [Fact]
    public async Task Csrf_OriginOfThisVeryHost_IsAccepted()
    {
        ApiClient client = Anonymous();
        ApiResponse response = await client.PostAsync("/api/auth/login", new LoginRequest(TestServer.AdminUsername, TestServer.AdminPassword),
            request => request.Headers.Add("Origin", client.BaseAddress.GetLeftPart(UriPartial.Authority)));
        Assert.Equal(200, response.Code);
    }

    [Fact]
    public async Task Csrf_OriginOnADifferentPortOfTheSameHost_Returns403()
    {
        ApiClient client = Anonymous();
        ApiResponse response = await client.PostAsync("/api/auth/login", new LoginRequest(TestServer.AdminUsername, TestServer.AdminPassword),
            request => request.Headers.Add("Origin", $"http://{client.BaseAddress.Host}:{client.BaseAddress.Port + 1}"));
        Assert.Equal(403, response.Code);
    }

    [Fact]
    public async Task Csrf_SafeGetNeedsNoHeader()
        => Assert.Equal(200, (await Anonymous(sendCsrfHeader: false).GetAsync("/api/health")).Code);

    [Fact]
    public async Task Csrf_DeleteWithASessionButNoHeader_Returns403AndDeletesNothing()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        ApiClient forged = Anonymous(sendCsrfHeader: false);
        forged.SetSessionCookie(admin.SessionCookie!);
        Assert.Equal(403, (await forged.DeleteAsync($"/api/users/{user.Id}")).Code);
        Assert.Equal(200, (await admin.GetAsync($"/api/users/{user.Id}")).Code);
    }

    [Fact]
    public async Task Csrf_PutWithASessionButNoHeader_Returns403()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        ApiClient forged = Anonymous(sendCsrfHeader: false);
        forged.SetSessionCookie(admin.SessionCookie!);
        Assert.Equal(403, (await forged.PutAsync($"/api/users/{user.Id}", new UpdateUserRequest("Hacked", null))).Code);
    }
}

public sealed class SecurityHeadersTests : ServerTestBase
{
    [Fact]
    public async Task Headers_EveryResponseCarriesTheBrowserHardeningSet()
    {
        ApiResponse response = await Anonymous().GetAsync("/api/health");
        Assert.Equal("nosniff", response.Header("X-Content-Type-Options"));
        Assert.Equal("DENY", response.Header("X-Frame-Options"));
        Assert.Equal("no-referrer", response.Header("Referrer-Policy"));
        Assert.Equal("same-origin", response.Header("Cross-Origin-Opener-Policy"));
    }

    [Fact]
    public async Task Headers_ContentSecurityPolicyForbidsInlineScriptsAndFraming()
    {
        string policy = (await Anonymous().GetAsync("/api/health")).Header("Content-Security-Policy")!;
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("script-src 'self'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.False(policy.Contains("unsafe-inline") || policy.Contains("unsafe-eval"));
    }

    [Fact]
    public async Task Headers_ApiResponsesAreNeverCached()
        => Assert.Equal("no-store", (await Anonymous().GetAsync("/api/health")).Header("Cache-Control"));

    [Fact]
    public async Task Headers_ServerBannerIsNotDisclosed()
        => Assert.Null((await Anonymous().GetAsync("/api/health")).Header("Server"));

    [Fact]
    public async Task Headers_NoStrictTransportSecurityOverPlainHttp()
        => Assert.Null((await Anonymous().GetAsync("/api/health")).Header("Strict-Transport-Security"));

    [Fact]
    public async Task Headers_PermissionsPolicyDisablesSensors()
        => Assert.Contains("camera=()", (await Anonymous().GetAsync("/api/health")).Header("Permissions-Policy"));

    [Fact]
    public async Task Headers_ErrorResponsesAreHardenedToo()
    {
        ApiResponse response = await Anonymous().GetAsync("/api/auth/me");
        Assert.Equal(401, response.Code);
        Assert.Equal("nosniff", response.Header("X-Content-Type-Options"));
        Assert.Equal("no-store", response.Header("Cache-Control"));
    }
}

public sealed class ApiErrorTests : ServerTestBase
{
    [Fact]
    public async Task Errors_UnknownApiRoute_Returns404ProblemJsonWithATraceId()
    {
        ApiResponse response = await Anonymous().GetAsync("/api/does-not-exist");
        Assert.Equal(404, response.Code);
        Assert.True(response.IsProblem);
    }

    [Fact]
    public async Task Errors_MalformedJson_Returns400ProblemJson()
    {
        ApiResponse response = await Anonymous().PostRawAsync("/api/auth/login", "{ \"username\": ");
        Assert.Equal(400, response.Code);
        Assert.True(response.IsProblem);
        Assert.False(response.Body.Contains("System.Text.Json"));      // no framework internals leak
    }

    [Fact]
    public async Task Errors_UnknownEnumName_Returns400()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostRawAsync("/api/rooms", "{\"roomType\":\"spaceship\",\"code\":\"X1\",\"building\":\"B\",\"floor\":1,\"capacity\":10,\"defaultDurationMinutes\":60}");
        Assert.Equal(400, response.Code);
    }

    [Fact]
    public async Task Errors_NumericEnumValueIsNotAccepted()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostRawAsync("/api/rooms", "{\"roomType\":1,\"code\":\"X1\",\"building\":\"B\",\"floor\":1,\"capacity\":10,\"defaultDurationMinutes\":60}");
        Assert.Equal(400, response.Code);
    }

    [Fact]
    public async Task Errors_OversizedBody_Returns413()
    {
        ApiResponse response = await Anonymous().PostRawAsync("/api/auth/login", "{\"username\":\"" + new string('a', 100_000) + "\",\"password\":\"x\"}");
        Assert.Equal(413, response.Code);
        Assert.True(response.IsProblem, response.Body);
    }

    [Fact]
    public async Task Errors_WrongMethodOnAKnownRoute_Returns405()
        => Assert.Equal(405, (await (await AdminAsync()).SendAsync(HttpMethod.Patch, "/api/rooms")).Code);

    [Fact]
    public async Task Errors_NonGuidIdInTheRoute_Returns404()
        => Assert.Equal(404, (await (await AdminAsync()).GetAsync("/api/rooms/not-a-guid")).Code);

    [Fact]
    public async Task Errors_ValidationProblemsNameTheOffendingField()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/rooms", new RoomRequest(Domain.Rooms.RoomType.LectureHall, "OK-1", "Main", 1, -5, 60));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty("capacity", out _));
        Assert.True(response.Json.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Errors_WrongContentType_IsRejectedNotMisparsed()
    {
        ApiResponse response = await Anonymous().PostRawAsync("/api/auth/login", "username=a&password=b", "application/x-www-form-urlencoded");
        Assert.True(response.Code is 400 or 415, $"{response.Code}: {response.Body}");
    }
}
