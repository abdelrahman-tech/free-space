using System.Net;
using System.Net.Sockets;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;
using FreeSpace.Web.Lan;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FreeSpace.Web.Tests.Lan;

/// <summary>The real application started in LAN mode: HTTPS on every adapter, the generated certificate, and settings derived from the network.</summary>
public sealed class LanModeStartupTests
{
    private const string AdminConnection = "Host=127.0.0.1;Port=54318;Database=postgres;Username=freespace_app;Password=freespace-sandbox-pw";

    private static int FreePort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static async Task<(WebApplication App, int Port, string Database)> StartAsync(Dictionary<string, string?>? extra = null)
    {
        PgConnectionSettings admin = PgConnectionSettings.Parse(Environment.GetEnvironmentVariable("FREESPACE_TEST_DB") is { Length: > 0 } configured ? configured : AdminConnection);
        string database = "fs_lan_" + Guid.NewGuid().ToString("N")[..12];
        await using (PgConnection connection = await PgConnection.OpenAsync(admin)) await connection.ExecuteAsync($"CREATE DATABASE {database}");
        int port = FreePort();
        Dictionary<string, string?> settings = new()
        {
            ["FreeSpace:ConnectionString"] = $"Host={admin.Host};Port={admin.Port};Database={database};Username={admin.Username};Password='{admin.Password}'",
            ["FreeSpace:SessionSigningKey"] = Convert.ToBase64String(new byte[48]),
            ["FreeSpace:SecureCookies"] = "true",
            ["FreeSpace:PasswordIterations"] = "1000",
            ["FreeSpace:Lan:Enabled"] = "true",
            ["FreeSpace:Lan:HttpsPort"] = port.ToString(),
            ["FreeSpace:Lan:CertificatePath"] = Path.Combine(Path.GetTempPath(), "fs-lan-" + Guid.NewGuid().ToString("N"), "cert.pfx"),
            ["FreeSpace:Bootstrap:AdminUsername"] = "lan.admin",
            ["FreeSpace:Bootstrap:AdminPassword"] = "Lan-Admin-Pass-1!",
        };
        foreach ((string key, string? value) in extra ?? []) settings[key] = value;
        WebApplication app = await FreeSpaceApplication.CreateAsync([], builder =>
        {
            builder.Configuration.AddInMemoryCollection(settings);
            builder.Logging.ClearProviders();
        });
        await app.StartAsync();
        return (app, port, database);
    }

    private static async Task StopAsync(WebApplication app, string database)
    {
        await app.StopAsync();
        await app.DisposeAsync();
        PgConnectionSettings admin = PgConnectionSettings.Parse(Environment.GetEnvironmentVariable("FREESPACE_TEST_DB") is { Length: > 0 } configured ? configured : AdminConnection);
        await using PgConnection connection = await PgConnection.OpenAsync(admin);
        await connection.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
    }

    private static HttpClient TrustingClient()
        => new(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });

    [Fact]
    public async Task Startup_LanEnabled_ServesHttpsWithTheGeneratedCertificate()
    {
        (WebApplication app, int port, string database) = await StartAsync();
        try
        {
            using HttpClient client = TrustingClient();
            HttpResponseMessage response = await client.GetAsync($"https://127.0.0.1:{port}/api/rooms/available");
            Assert.Equal(401, (int)response.StatusCode);   // reached the API over TLS; anonymous callers are refused
        }
        finally { await StopAsync(app, database); }
    }

    [Fact]
    public async Task Startup_LanEnabled_ADifferentHostHeaderIsStillRefused()
    {
        (WebApplication app, int port, string database) = await StartAsync();
        try
        {
            using HttpClient client = TrustingClient();
            using HttpRequestMessage request = new(HttpMethod.Get, $"https://127.0.0.1:{port}/api/rooms/available");
            request.Headers.Host = "evil.example";
            Assert.Equal(400, (int)(await client.SendAsync(request)).StatusCode);
        }
        finally { await StopAsync(app, database); }
    }

    [Fact]
    public async Task Startup_LanEnabled_RegistersThePlanWithTheDerivedBaseUrl()
    {
        (WebApplication app, int port, string database) = await StartAsync();
        try
        {
            LanPlan plan = app.Services.GetRequiredService<LanPlan>();
            Assert.True(plan.PublicBaseUrl.EndsWith($":{port}", StringComparison.Ordinal) && plan.PublicBaseUrl.StartsWith("https://", StringComparison.Ordinal));
        }
        finally { await StopAsync(app, database); }
    }

    [Fact]
    public async Task Startup_LanEnabled_ExplicitPublicBaseUrlWins()
    {
        (WebApplication app, _, string database) = await StartAsync(new() { ["FreeSpace:PublicBaseUrl"] = "https://freespace.college.edu" });
        try { Assert.Equal("https://freespace.college.edu", app.Services.GetRequiredService<LanPlan>().PublicBaseUrl); }
        finally { await StopAsync(app, database); }
    }

    [Fact]
    public async Task Startup_LanEnabled_ProductionHostFilteringIsSatisfiedWithoutManualAllowedHosts()
    {
        // no AllowedHosts anywhere and not Development: LAN mode supplies the list, so validation passes
        (WebApplication app, _, string database) = await StartAsync();
        try { Assert.True(app.Services.GetRequiredService<LanPlan>().AllowedHosts.Contains("localhost")); }
        finally { await StopAsync(app, database); }
    }

    [Fact]
    public async Task Startup_LanEnabled_SecondStartReusesTheCertificateFile()
    {
        string path = Path.Combine(Path.GetTempPath(), "fs-lan-" + Guid.NewGuid().ToString("N"), "cert.pfx");
        (WebApplication first, _, string database) = await StartAsync(new() { ["FreeSpace:Lan:CertificatePath"] = path });
        DateTime written = File.GetLastWriteTimeUtc(path);
        await first.StopAsync();
        await first.DisposeAsync();
        (WebApplication second, _, string secondDatabase) = await StartAsync(new() { ["FreeSpace:Lan:CertificatePath"] = path });
        try { Assert.Equal(written, File.GetLastWriteTimeUtc(path)); }
        finally { await StopAsync(second, secondDatabase); await using (PgConnection c = await PgConnection.OpenAsync(PgConnectionSettings.Parse(AdminConnection))) await c.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)"); }
    }

    [Fact]
    public async Task Startup_LanDisabled_HasNoPlanRegistered()
    {
        (WebApplication app, _, string database) = await StartAsync(new()
        {
            ["FreeSpace:Lan:Enabled"] = "false", ["FreeSpace:PublicBaseUrl"] = "http://localhost:5080", ["AllowedHosts"] = "localhost",
        });
        try { Assert.Null(app.Services.GetService<LanPlan>()); }
        finally { await StopAsync(app, database); }
    }

    [Fact]
    public async Task Startup_CertificateCannotBeWritten_FailsWithAnExplanationNotAStackTrace()
    {
        string blocker = Path.GetTempFileName();   // a file where a folder is needed
        FreeSpace.Web.Hosting.StartupFailedException error = await Assert.ThrowsAsync<FreeSpace.Web.Hosting.StartupFailedException>(async () =>
        {
            (WebApplication app, _, string database) = await StartAsync(new() { ["FreeSpace:Lan:CertificatePath"] = Path.Combine(blocker, "sub", "cert.pfx") });
            await StopAsync(app, database);
        });
        Assert.Contains("certificate", error.Message);
    }
}
