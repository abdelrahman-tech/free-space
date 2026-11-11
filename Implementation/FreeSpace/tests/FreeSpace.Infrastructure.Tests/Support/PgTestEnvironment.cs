using System.Security.Cryptography;
using System.Text;
using FreeSpace.Infrastructure.Persistence;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Support;

/// <summary>
/// Where the integration tests find PostgreSQL. Set <c>FREESPACE_TEST_DB</c> to a connection string of a role that may CREATE DATABASE
/// (for example <c>Host=localhost;Database=postgres;Username=me;Password=…</c>). Without it the sandbox cluster from
/// <c>scripts/start-pg18-sandbox.sh</c> is used; its password is a throw-away value that only exists on that loopback-only test server.
/// </summary>
internal static class PgTestEnvironment
{
    public const string VariableName = "FREESPACE_TEST_DB";
    private const string SandboxConnectionString = "Host=127.0.0.1;Port=54318;Database=postgres;Username=freespace_app;Password=freespace-sandbox-pw;Application Name=FreeSpaceTests";

    public static PgConnectionSettings AdminSettings
        => PgConnectionSettings.Parse(Environment.GetEnvironmentVariable(VariableName) is { Length: > 0 } configured ? configured : SandboxConnectionString);
}

/// <summary>A database that exists only for the lifetime of one test class. Dropping uses FORCE so leaked pooled connections cannot block it.</summary>
internal sealed class TemporaryDatabase : IAsyncDisposable
{
    private TemporaryDatabase(string name, PgConnectionSettings settings)
    {
        Name = name;
        Settings = settings;
    }

    public string Name { get; }

    public PgConnectionSettings Settings { get; }

    public static Task<TemporaryDatabase> CreateAsync(Func<PgConnectionSettings, PgConnectionSettings>? customise = null) => CreateCoreAsync(null, customise);

    /// <summary>A database cloned from the fully migrated template: milliseconds instead of re-running the migrations.</summary>
    public static async Task<TemporaryDatabase> CreateMigratedAsync(Func<PgConnectionSettings, PgConnectionSettings>? customise = null)
        => await CreateCoreAsync(await MigratedTemplate.EnsureAsync(), customise);

    private static async Task<TemporaryDatabase> CreateCoreAsync(string? template, Func<PgConnectionSettings, PgConnectionSettings>? customise)
    {
        string name = "fs_test_" + Guid.NewGuid().ToString("N")[..16];
        await using (PgConnection admin = await PgConnection.OpenAsync(PgTestEnvironment.AdminSettings))
        {
            string templateClause = template is null ? string.Empty : $" TEMPLATE {template}";
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await admin.ExecuteAsync($"CREATE DATABASE {name} ENCODING 'UTF8'{templateClause}");
                    break;
                }
                catch (PgException error) when (error.SqlState == "55006" && attempt < 50)   // template still has a closing session
                {
                    await Task.Delay(100);
                }
            }
        }
        PgConnectionSettings settings = PgTestEnvironment.AdminSettings with { Database = name };
        return new TemporaryDatabase(name, customise?.Invoke(settings) ?? settings);
    }

    public async ValueTask DisposeAsync()
    {
        await using PgConnection admin = await PgConnection.OpenAsync(PgTestEnvironment.AdminSettings);
        await DropAsync(admin, Name);
    }

    /// <summary>
    /// DROP ... WITH (FORCE) also tries to terminate an autovacuum worker that happens to be inside the fresh clone, which a
    /// non-superuser may not do (SQLSTATE 42501). The worker leaves within moments, so the drop is simply retried.
    /// </summary>
    internal static async Task DropAsync(PgConnection admin, string databaseName)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await admin.ExecuteAsync($"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE)");
                return;
            }
            catch (PgException error) when (error.SqlState == InsufficientPrivilegeSqlState && attempt < 50)
            {
                await Task.Delay(100);
            }
        }
    }

    private const string InsufficientPrivilegeSqlState = "42501";
}

/// <summary>Fixture giving a test class its own empty database.</summary>
public sealed class EmptyDatabaseFixture : IAsyncLifetime
{
    private TemporaryDatabase? _database;

    internal PgConnectionSettings Settings => (_database ?? throw new InvalidOperationException("The fixture was not initialised.")).Settings;

    public async Task InitializeAsync() => _database = await TemporaryDatabase.CreateAsync();

    public async Task DisposeAsync()
    {
        if (_database is not null) await _database.DisposeAsync();
    }
}

/// <summary>
/// A database holding the migrated schema, named after the migrations' checksums so it is rebuilt only when a migration changes.
/// Older templates are dropped when a new one is created.
/// </summary>
internal static class MigratedTemplate
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _name;

    public static async Task<string> EnsureAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_name is not null) return _name;
            string fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(MigrationScript.LoadEmbedded().Select(script => script.Checksum)))))[..12];
            string name = "fs_tpl_" + fingerprint;
            await using PgConnection admin = await PgConnection.OpenAsync(PgTestEnvironment.AdminSettings);
            PgResultSet existing = await admin.QueryAsync("SELECT count(*) AS n FROM pg_database WHERE datname = $1", [name]);
            if (existing.Rows[0].GetInt64("n") == 0)
            {
                PgResultSet stale = await admin.QueryAsync("SELECT datname FROM pg_database WHERE datname LIKE 'fs\\_tpl\\_%'");
                foreach (PgRow row in stale.Rows) await TemporaryDatabase.DropAsync(admin, row.GetString("datname"));
                await admin.ExecuteAsync($"CREATE DATABASE {name} ENCODING 'UTF8'");
                await using PgDataSource source = new(PgTestEnvironment.AdminSettings with { Database = name, MaximumPoolSize = 1 });
                await new Migrator(source).MigrateAsync();
            }
            _name = name;
            return name;
        }
        finally
        {
            Gate.Release();
        }
    }
}

/// <summary>Fixture giving a test class its own database with the full schema applied.</summary>
public sealed class MigratedDatabaseFixture : IAsyncLifetime
{
    private TemporaryDatabase? _database;

    internal PgConnectionSettings Settings => (_database ?? throw new InvalidOperationException("The fixture was not initialised.")).Settings;

    public async Task InitializeAsync() => _database = await TemporaryDatabase.CreateMigratedAsync();

    public async Task DisposeAsync()
    {
        if (_database is not null) await _database.DisposeAsync();
    }
}
