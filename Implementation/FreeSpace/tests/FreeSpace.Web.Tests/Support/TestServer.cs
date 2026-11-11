using System.Security.Cryptography;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;
using FreeSpace.Web;
using FreeSpace.Web.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FreeSpace.Web.Tests.Support;

/// <summary>
/// The real application on a real Kestrel socket (127.0.0.1, free port) against its own freshly created PostgreSQL database.
/// Set <c>FREESPACE_TEST_DB</c> to a connection string of a role that may CREATE DATABASE; without it the sandbox cluster is used.
/// </summary>
public sealed class TestServer : IAsyncDisposable
{
    public const string AdminUsername = "root.admin";
    public const string AdminPassword = "Root-Admin-Pass-1!";
    public const string PublicBaseUrl = "https://freespace.test";
    public const string DefaultPassword = "Instructor-Pass-1!";

    private const string SandboxConnectionString = "Host=127.0.0.1;Port=54318;Database=postgres;Username=freespace_app;Password=freespace-sandbox-pw;Application Name=FreeSpaceWebTests";

    private static readonly string SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    private readonly PgConnectionSettings _admin;
    private bool _stopped;

    private readonly string _databaseConnectionString;

    private TestServer(WebApplication app, Uri address, ManualTimeProvider clock, PgConnectionSettings admin, string databaseName, string databaseConnectionString, CapturingLoggerProvider logs)
    {
        Logs = logs;
        _databaseConnectionString = databaseConnectionString;
        App = app;
        Address = address;
        Clock = clock;
        _admin = admin;
        DatabaseName = databaseName;
    }

    public WebApplication App { get; }

    public Uri Address { get; }

    public ManualTimeProvider Clock { get; }

    /// <summary>Everything the server logged at Information level or above.</summary>
    public CapturingLoggerProvider Logs { get; }

    public string DatabaseName { get; }

    public static async Task<TestServer> StartAsync(Dictionary<string, string?>? overrides = null, bool bootstrapAdmin = true, string? existingDatabase = null, DateTimeOffset? clockStart = null)
    {
        PgConnectionSettings admin = PgConnectionSettings.Parse(Environment.GetEnvironmentVariable("FREESPACE_TEST_DB") is { Length: > 0 } configured ? configured : SandboxConnectionString);
        string database = existingDatabase ?? "fs_web_" + Guid.NewGuid().ToString("N")[..16];
        if (existingDatabase is null)
        {
            await using PgConnection connection = await PgConnection.OpenAsync(admin);
            await connection.ExecuteAsync($"CREATE DATABASE {database} ENCODING 'UTF8'");
        }

        ManualTimeProvider clock = new(clockStart ?? DateTimeOffset.UtcNow);
        CapturingLoggerProvider logs = new();
        string connectionString = $"Host={admin.Host};Port={admin.Port};Database={database};Username={admin.Username};Password='{admin.Password}';Application Name=FreeSpaceWebTests";
        Dictionary<string, string?> settings = new()
        {
            ["AllowedHosts"] = "127.0.0.1;localhost",                    // production rules apply: the test host must name itself
            ["FreeSpace:ConnectionString"] = connectionString,
            ["FreeSpace:PublicBaseUrl"] = PublicBaseUrl,
            ["FreeSpace:SessionSigningKey"] = SigningKey,
            ["FreeSpace:SecureCookies"] = "false",                       // plain http on loopback
            ["FreeSpace:PasswordIterations"] = "1000",                   // keep PBKDF2 fast in tests
            ["FreeSpace:AutoCheckoutIntervalSeconds"] = "3600",          // tests drive the worker explicitly
            ["FreeSpace:ApiRequestsPerMinute"] = "100000",
            ["FreeSpace:LoginRequestsPerMinute"] = "100000",
        };
        if (bootstrapAdmin)
        {
            settings["FreeSpace:Bootstrap:AdminUsername"] = AdminUsername;
            settings["FreeSpace:Bootstrap:AdminPassword"] = AdminPassword;
        }
        foreach ((string key, string? value) in overrides ?? []) settings[key] = value;

        WebApplication app;
        try
        {
            app = await FreeSpaceApplication.CreateAsync([], builder =>
            {
                builder.Configuration.AddInMemoryCollection(settings);
                builder.Logging.ClearProviders();
                builder.Logging.AddProvider(logs);
                builder.WebHost.UseUrls("http://127.0.0.1:0");
            }, clock);
        }
        catch
        {
            if (existingDatabase is null) await DropAsync(admin, database);
            throw;
        }
        await app.StartAsync();
        Uri address = new(app.Urls.First());
        return new TestServer(app, address, clock, admin, database, connectionString, logs);
    }

    public ApiClient NewClient(bool sendCsrfHeader = true) => new(Address, sendCsrfHeader);

    public T Service<T>() where T : notnull => App.Services.GetRequiredService<T>();

    /// <summary>The background maintenance worker the host runs (hosted services are not resolvable by their own type).</summary>
    public MaintenanceWorker Worker => App.Services.GetServices<IHostedService>().OfType<MaintenanceWorker>().Single();

    /// <summary>A direct connection to this server's database, for asserting on (or deliberately breaking) stored state.</summary>
    public Task<PgConnection> OpenDatabaseAsync() => PgConnection.OpenAsync(PgConnectionSettings.Parse(_databaseConnectionString));

    /// <summary>Kills every connection to this server's database, as a database restart or failover would.</summary>
    public async Task TerminateDatabaseConnectionsAsync()
    {
        await using PgConnection connection = await PgConnection.OpenAsync(_admin);
        await connection.QueryAsync($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{DatabaseName}'");
    }

    /// <summary>A client already signed in as the bootstrap administrator.</summary>
    public async Task<ApiClient> AdminClientAsync()
    {
        ApiClient client = NewClient();
        ApiResponse response = await client.LoginAsync(AdminUsername, AdminPassword);
        Assert.Equal(200, response.Code);
        return client;
    }

    /// <summary>Stops the web server but keeps the database, so a second server can be started on the same data.</summary>
    public async Task StopKeepingDatabaseAsync()
    {
        if (_stopped) return;
        _stopped = true;
        await App.StopAsync();
        await App.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopKeepingDatabaseAsync();
        await DropAsync(_admin, DatabaseName);
    }

    private static async Task DropAsync(PgConnectionSettings admin, string database)
    {
        await using PgConnection connection = await PgConnection.OpenAsync(admin);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await connection.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
                return;
            }
            catch (PgException error) when (error.SqlState == "42501" && attempt < 50)   // an autovacuum worker cannot be terminated by this role; it leaves shortly
            {
                await Task.Delay(100);
            }
        }
    }
}
