using FreeSpace.Domain.Common;
using FreeSpace.TestKit;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Hosting;

/// <summary>The production host check, as the real application applies it at startup (OWASP A02, F-07).</summary>
public sealed class StartupAllowedHostsTests
{
    private static async Task<string> RefusedAsync(string? allowedHosts)
    {
        DomainValidationException error = await Assert.ThrowsAsync<DomainValidationException>(
            async () => await (await TestServer.StartAsync(new() { ["AllowedHosts"] = allowedHosts })).DisposeAsync());
        return error.ParameterName;
    }

    [Fact] public async Task Startup_WildcardHost_IsRefusedInProduction() => Assert.Equal("AllowedHosts", await RefusedAsync("*"));

    [Fact] public async Task Startup_EmptyHostList_IsRefusedInProduction() => Assert.Equal("AllowedHosts", await RefusedAsync(string.Empty));

    [Fact] public async Task Startup_MissingHostList_IsRefusedInProduction() => Assert.Equal("AllowedHosts", await RefusedAsync(null));

    [Fact] public async Task Startup_WildcardHiddenInsideAList_IsRefusedInProduction() => Assert.Equal("AllowedHosts", await RefusedAsync("freespace.college.edu;*"));

    [Fact]
    public async Task Startup_ExplicitHostNames_AreAccepted()
    {
        await using TestServer server = await TestServer.StartAsync(new() { ["AllowedHosts"] = "freespace.college.edu;127.0.0.1" });
        Assert.Equal(200, (await server.NewClient().GetAsync("/api/health")).Code);
    }
}

/// <summary>Host filtering itself: a request for any other name never reaches the application.</summary>
public sealed class HostFilteringTests : ServerTestBase
{
    protected override Dictionary<string, string?>? Overrides => new() { ["AllowedHosts"] = "127.0.0.1;freespace.college.edu" };

    private Task<ApiResponse> WithHostAsync(string host, string path = "/api/health") => Anonymous().GetAsync(path, request => request.Headers.Host = host);

    [Fact] public async Task Host_ListedName_IsServed() => Assert.Equal(200, (await WithHostAsync("freespace.college.edu")).Code);

    [Fact] public async Task Host_ListedNameInAnotherCase_IsServed() => Assert.Equal(200, (await WithHostAsync("FreeSpace.College.EDU")).Code);

    [Fact] public async Task Host_ListedNameWithAnyPort_IsServed() => Assert.Equal(200, (await WithHostAsync("freespace.college.edu:8443")).Code);

    [Fact] public async Task Host_UnlistedName_IsRejectedWith400() => Assert.Equal(400, (await WithHostAsync("evil.example")).Code);

    [Fact] public async Task Host_LookAlikeSuffix_IsRejected() => Assert.Equal(400, (await WithHostAsync("freespace.college.edu.evil.example")).Code);

    [Fact] public async Task Host_UnlistedName_CannotReachThePagesEither() => Assert.Equal(400, (await WithHostAsync("evil.example", "/")).Code);
}
