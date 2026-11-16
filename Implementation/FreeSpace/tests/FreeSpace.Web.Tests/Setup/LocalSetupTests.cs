using System.Text.Json;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;
using FreeSpace.Web.Setup;

namespace FreeSpace.Web.Tests.Setup;

/// <summary>First-run setup against a real PostgreSQL: creates the application role and database, then writes the local config file.</summary>
public sealed class LocalSetupTests
{
    private const string SandboxConnection = "Host=127.0.0.1;Port=54318;Database=postgres;Username=freespace_app;Password=freespace-sandbox-pw";

    private static PgConnectionSettings Superuser()
        => PgConnectionSettings.Parse(Environment.GetEnvironmentVariable("FREESPACE_TEST_DB") is { Length: > 0 } configured ? configured : SandboxConnection);

    private static (SetupArguments Arguments, string Output) ArgumentsFor(string suffix, bool force = false)
    {
        PgConnectionSettings admin = Superuser();
        string output = Path.Combine(Path.GetTempPath(), "fs-setup-" + Guid.NewGuid().ToString("N"), "freespace.local.json");
        SetupArguments arguments = new()
        {
            Host = admin.Host, Port = admin.Port, SuperuserName = admin.Username, SuperuserPassword = admin.Password,
            DatabaseName = "fs_setup_" + suffix, RoleName = "fs_setup_role_" + suffix, OutputPath = output, Force = force, AdminUsername = "demo.admin",
        };
        return (arguments, output);
    }

    private static async Task CleanAsync(SetupArguments arguments)
    {
        await using PgConnection connection = await PgConnection.OpenAsync(Superuser());
        await connection.ExecuteAsync($"DROP DATABASE IF EXISTS \"{arguments.DatabaseName}\" WITH (FORCE)");
        await connection.ExecuteAsync($"DROP ROLE IF EXISTS \"{arguments.RoleName}\"");
    }

    private static string NewSuffix() => Guid.NewGuid().ToString("N")[..10];

    [Fact]
    public async Task Run_FreshServer_CreatesRoleDatabaseAndConfigFile()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix());
        try
        {
            SetupResult result = await LocalSetup.RunAsync(arguments, CancellationToken.None);
            Assert.True(File.Exists(output));
            Assert.True(result.CreatedDatabase && result.CreatedRole);
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task Run_TheWrittenConnectionString_ActuallyConnectsAsTheNewRole()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix());
        try
        {
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            using JsonDocument json = JsonDocument.Parse(await File.ReadAllTextAsync(output));
            string connectionString = json.RootElement.GetProperty("FreeSpace").GetProperty("ConnectionString").GetString()!;
            await using PgConnection connection = await PgConnection.OpenAsync(PgConnectionSettings.Parse(connectionString));
            Assert.Equal(arguments.RoleName, (await connection.QueryAsync("SELECT current_user")).Rows[0].GetString(0));
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task Run_ConfigFile_ContainsKeyAdminAndLanSettings()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix());
        try
        {
            SetupResult result = await LocalSetup.RunAsync(arguments, CancellationToken.None);
            using JsonDocument json = JsonDocument.Parse(await File.ReadAllTextAsync(output));
            JsonElement section = json.RootElement.GetProperty("FreeSpace");
            Assert.True(Convert.FromBase64String(section.GetProperty("SessionSigningKey").GetString()!).Length >= 32);
            Assert.Equal("demo.admin", section.GetProperty("Bootstrap").GetProperty("AdminUsername").GetString());
            Assert.Equal(result.AdminPassword, section.GetProperty("Bootstrap").GetProperty("AdminPassword").GetString());
            Assert.True(section.GetProperty("Lan").GetProperty("Enabled").GetBoolean());
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task Run_ExistingConfigFile_IsNotOverwrittenWithoutForce()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix());
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, "{\"keep\":true}");
        try
        {
            await Assert.ThrowsAsync<SetupException>(() => LocalSetup.RunAsync(arguments, CancellationToken.None));
            Assert.Equal("{\"keep\":true}", await File.ReadAllTextAsync(output));
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task Run_RefusedOverwrite_DoesNotTouchTheDatabaseServer()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix());
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, "{}");
        try
        {
            await Assert.ThrowsAsync<SetupException>(() => LocalSetup.RunAsync(arguments, CancellationToken.None));
            await using PgConnection connection = await PgConnection.OpenAsync(Superuser());
            Assert.Equal(0, (await connection.QueryAsync("SELECT 1 FROM pg_database WHERE datname = $1", [arguments.DatabaseName])).Rows.Count);
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task Run_WithForce_ReusesExistingRoleAndDatabaseAndRotatesThePassword()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix(), force: true);
        try
        {
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            SetupResult second = await LocalSetup.RunAsync(arguments, CancellationToken.None);
            Assert.False(second.CreatedDatabase || second.CreatedRole);
            using JsonDocument json = JsonDocument.Parse(await File.ReadAllTextAsync(output));
            await using PgConnection connection = await PgConnection.OpenAsync(PgConnectionSettings.Parse(json.RootElement.GetProperty("FreeSpace").GetProperty("ConnectionString").GetString()!));
            Assert.Equal(1, (await connection.QueryAsync("SELECT 1")).Rows.Count);
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task Run_WrongSuperuserPassword_FailsWithAPgException()
    {
        (SetupArguments arguments, _) = ArgumentsFor(NewSuffix());
        SetupArguments wrong = arguments with { SuperuserPassword = "definitely-wrong" };
        await Assert.ThrowsAsync<PgException>(() => LocalSetup.RunAsync(wrong, CancellationToken.None));
    }

    [Fact]
    public async Task Run_UnreachableServer_ThrowsSoTheStartupDiagnosticsCanExplainIt()
    {
        (SetupArguments arguments, _) = ArgumentsFor(NewSuffix());
        SetupArguments closed = arguments with { Port = 1 };
        await Assert.ThrowsAsync<System.Net.Sockets.SocketException>(() => LocalSetup.RunAsync(closed, CancellationToken.None));
    }

    [Fact]
    public async Task Run_ConfigFileHolderFolder_IsCreatedWhenMissing()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix());
        try
        {
            Assert.False(Directory.Exists(Path.GetDirectoryName(output)!));
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            Assert.True(Directory.Exists(Path.GetDirectoryName(output)!));
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task Run_ExistingDatabaseOwnedBySomeoneElse_StillLetsTheNewRoleCreateTables()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix());
        await using (PgConnection admin = await PgConnection.OpenAsync(Superuser())) await admin.ExecuteAsync($"CREATE DATABASE \"{arguments.DatabaseName}\"");   // owned by the administrator, as a hand-made database would be
        try
        {
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            using JsonDocument json = JsonDocument.Parse(await File.ReadAllTextAsync(output));
            await using PgConnection app = await PgConnection.OpenAsync(PgConnectionSettings.Parse(json.RootElement.GetProperty("FreeSpace").GetProperty("ConnectionString").GetString()!));
            await app.ExecuteAsync("CREATE TABLE probe (id int)");
            Assert.Equal(0, (await app.QueryAsync("SELECT 1 FROM probe")).Rows.Count);
        }
        finally { await CleanAsync(arguments); }
    }

    private static async Task<JsonElement> ConfigOfAsync(string output) => JsonDocument.Parse(await File.ReadAllTextAsync(output)).RootElement.GetProperty("FreeSpace").Clone();

    private static async Task SeedUsersTableAsync(SetupArguments arguments, int rows)
    {
        // stands in for "the application already ran here": setup only looks at whether users exist
        await using PgConnection admin = await PgConnection.OpenAsync(Superuser() with { Database = arguments.DatabaseName });
        await admin.ExecuteAsync("CREATE TABLE IF NOT EXISTS users (user_id int)");
        for (int row = 0; row < rows; row++) await admin.ExecuteAsync($"INSERT INTO users VALUES ({row})");
    }

    [Fact]
    public async Task RunExisting_DatabaseAlreadyHasUsers_NoNewAdministratorPasswordIsOffered()
    {
        (SetupArguments arguments, _) = ArgumentsFor(NewSuffix(), force: true);
        try
        {
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            await SeedUsersTableAsync(arguments, 1);
            SetupResult second = await LocalSetup.RunAsync(arguments, CancellationToken.None);
            Assert.Null(second.AdminPassword);
            Assert.True(second.ExistingAccountsKept);
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task RunExisting_DatabaseAlreadyHasUsers_TheFileCarriesNoBootstrapSection()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix(), force: true);
        try
        {
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            await SeedUsersTableAsync(arguments, 2);
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            Assert.False((await ConfigOfAsync(output)).TryGetProperty("Bootstrap", out _));
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task RunExisting_DatabaseAlreadyHasUsers_ConnectionAndKeyAreStillWritten()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix(), force: true);
        try
        {
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            await SeedUsersTableAsync(arguments, 1);
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            JsonElement config = await ConfigOfAsync(output);
            await using PgConnection connection = await PgConnection.OpenAsync(PgConnectionSettings.Parse(config.GetProperty("ConnectionString").GetString()!));
            Assert.Equal(1, (await connection.QueryAsync("SELECT 1")).Rows.Count);
            Assert.True(Convert.FromBase64String(config.GetProperty("SessionSigningKey").GetString()!).Length >= 32);
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task RunExisting_UsersTableExistsButIsEmpty_StillCreatesTheFirstAdministrator()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix(), force: true);
        try
        {
            await LocalSetup.RunAsync(arguments, CancellationToken.None);
            await SeedUsersTableAsync(arguments, 0);
            SetupResult second = await LocalSetup.RunAsync(arguments, CancellationToken.None);
            Assert.False(second.ExistingAccountsKept);
            Assert.True((await ConfigOfAsync(output)).TryGetProperty("Bootstrap", out _));
        }
        finally { await CleanAsync(arguments); }
    }

    [Fact]
    public async Task RunExisting_FreshDatabase_CreatesTheFirstAdministrator()
    {
        (SetupArguments arguments, string output) = ArgumentsFor(NewSuffix());
        try
        {
            SetupResult result = await LocalSetup.RunAsync(arguments, CancellationToken.None);
            Assert.False(result.ExistingAccountsKept);
            Assert.NotNull(result.AdminPassword);
            Assert.True((await ConfigOfAsync(output)).TryGetProperty("Bootstrap", out _));
        }
        finally { await CleanAsync(arguments); }
    }
}
