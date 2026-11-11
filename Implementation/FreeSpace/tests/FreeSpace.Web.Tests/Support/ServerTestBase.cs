using FreeSpace.TestKit;
using FreeSpace.Web.Api;

namespace FreeSpace.Web.Tests.Support;

/// <summary>Every test gets its own database and its own running server, so tests cannot influence each other.</summary>
public abstract class ServerTestBase : IAsyncLifetime
{
    private readonly List<IDisposable> _disposables = [];

    public TestServer Server { get; private set; } = null!;

    /// <summary>Configuration keys (such as <c>FreeSpace:LoginRequestsPerMinute</c>) this test class overrides.</summary>
    protected virtual Dictionary<string, string?>? Overrides => null;

    /// <summary>Fixed starting instant for the server's clock; null means "now". Fix it when a test depends on the calendar day.</summary>
    protected virtual DateTimeOffset? ClockStart => null;

    public async Task InitializeAsync() => Server = await TestServer.StartAsync(Overrides, clockStart: ClockStart);

    public async Task DisposeAsync()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
        if (Server is not null) await Server.DisposeAsync();
    }

    protected T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    protected async Task<ApiClient> AdminAsync() => Track(await Server.AdminClientAsync());

    protected ApiClient Anonymous(bool sendCsrfHeader = true) => Track(Server.NewClient(sendCsrfHeader));

    protected async Task<ApiClient> SignedInAsync(string username, string password = TestServer.DefaultPassword) => Track(await Scenario.SignInAsync(Server, username, password));

    protected async Task<(ApiClient Client, UserDto User)> NewInstructorSessionAsync(ApiClient admin, string[]? permissionCodes = null)
    {
        UserDto user = await Scenario.CreateInstructorAsync(admin, permissionCodes: permissionCodes);
        return (await SignedInAsync(user.Username), user);
    }

    protected async Task<TestPhone> ReadyPhoneAsync(ApiClient admin, string? username = null) => Track(await Scenario.CreateReadyPhoneAsync(Server, admin, username));
}
