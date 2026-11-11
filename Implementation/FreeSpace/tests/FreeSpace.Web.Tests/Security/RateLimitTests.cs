using FreeSpace.TestKit;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Security;

public sealed class LoginRateLimitTests : ServerTestBase
{
    protected override Dictionary<string, string?>? Overrides => new() { ["FreeSpace:LoginRequestsPerMinute"] = "3" };

    private async Task<List<ApiResponse>> WrongLoginsAsync(ApiClient client, int count)
    {
        List<ApiResponse> responses = [];
        for (int attempt = 0; attempt < count; attempt++) responses.Add(await client.LoginAsync("nobody.here", "Wrong-Password-1"));
        return responses;
    }

    [Fact]
    public async Task Login_FourthAttemptWithinAMinute_Returns429WithAPlausibleRetryAfter()
    {
        ApiClient client = Anonymous();
        List<ApiResponse> responses = await WrongLoginsAsync(client, 4);
        Assert.Equal([401, 401, 401, 429], responses.Select(response => response.Code));
        int retryAfter = int.Parse(responses[3].Header("Retry-After")!);
        Assert.InRange(retryAfter, 1, 60);
    }

    [Fact]
    public async Task Login_RotatingForwardedForValues_CannotEvadeTheLimitWhenTheProxyIsNotTrusted()
    {
        List<int> codes = [];
        for (int attempt = 0; attempt < 4; attempt++)
            codes.Add((await ForwardedLogin.FromAsync(Anonymous(), $"203.0.113.{attempt + 1}", "nobody." + attempt, "Wrong-Password-1")).Code);
        Assert.Equal([401, 401, 401, 429], codes);
    }

    [Fact]
    public async Task Login_RejectedResponse_IsProblemJsonThatTellsTheClientWhenToRetry()
    {
        ApiClient client = Anonymous();
        ApiResponse rejected = (await WrongLoginsAsync(client, 4))[3];
        Assert.True(rejected.IsProblem);
        Assert.Contains("try again", rejected.ProblemDetail);
    }

    [Fact]
    public async Task Login_CorrectPasswordAfterTheLimit_IsRejectedToo_SoThereIsNoGuessingOracle()
    {
        ApiClient client = Anonymous();
        await WrongLoginsAsync(client, 3);
        ApiResponse correct = await client.LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword);
        Assert.Equal(429, correct.Code);
        Assert.Null(client.SessionCookie);
    }

    [Fact]
    public async Task Login_SuccessfulLoginsCountAsWell_SoTheLimitCannotBeSidesteppedByAValidAccount()
    {
        ApiClient client = Anonymous();
        for (int attempt = 0; attempt < 3; attempt++) Assert.Equal(200, (await client.LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword)).Code);
        Assert.Equal(429, (await client.LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Login_OtherEndpointsAreUnaffectedByTheLoginLimit()
    {
        ApiClient client = Anonymous();
        await WrongLoginsAsync(client, 5);
        Assert.Equal(200, (await client.GetAsync("/api/health")).Code);
        Assert.Equal(401, (await client.GetAsync("/api/auth/me")).Code);
    }
}

public sealed class GlobalRateLimitTests : ServerTestBase
{
    protected override Dictionary<string, string?>? Overrides => new() { ["FreeSpace:ApiRequestsPerMinute"] = "20" };

    private static async Task<List<int>> HitAsync(ApiClient client, string path, int count)
    {
        List<int> codes = [];
        for (int attempt = 0; attempt < count; attempt++) codes.Add((await client.GetAsync(path)).Code);
        return codes;
    }

    [Fact]
    public async Task Global_TwentyFirstRequestWithinAMinute_Returns429()
    {
        List<int> codes = await HitAsync(Anonymous(), "/api/health", 22);
        Assert.Equal(20, codes.Count(code => code == 200));
        Assert.Equal(429, codes[20]);
        Assert.Equal(429, codes[21]);
    }

    [Fact]
    public async Task Global_UnauthorisedRequests_CountTowardsTheLimitToo()
    {
        List<int> codes = await HitAsync(Anonymous(), "/api/rooms", 21);
        Assert.Equal(20, codes.Count(code => code == 401));
        Assert.Equal(429, codes[20]);
    }

    [Fact]
    public async Task Global_LimitComesBeforeAuthentication_SoEvenAValidSessionIsThrottled()
    {
        ApiClient admin = await AdminAsync();                                        // one request spent on the login
        List<int> codes = await HitAsync(admin, "/api/rooms", 20);
        Assert.Equal(200, codes[18]);
        Assert.Equal(429, codes[19]);
    }

    [Fact]
    public async Task Global_RejectionBody_IsProblemJsonWithRetryAfterSeconds()
    {
        ApiClient client = Anonymous();
        await HitAsync(client, "/api/health", 20);
        ApiResponse rejected = await client.GetAsync("/api/health");
        Assert.Equal(429, rejected.Code);
        Assert.True(rejected.IsProblem);
        Assert.InRange(int.Parse(rejected.Header("Retry-After")!), 1, 60);
    }

    [Fact]
    public async Task Global_StaticFiles_AreNeverRateLimited()
    {
        List<int> codes = await HitAsync(Anonymous(), "/index.html", 40);
        Assert.DoesNotContain(429, codes);
    }
}
