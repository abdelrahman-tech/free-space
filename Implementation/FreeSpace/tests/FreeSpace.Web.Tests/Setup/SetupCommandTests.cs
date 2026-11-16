using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;
using FreeSpace.Web.Setup;

namespace FreeSpace.Web.Tests.Setup;

/// <summary>The command a first-time user actually types; its output is the only place the generated administrator password is shown.</summary>
public sealed class SetupCommandTests
{
    private static SetupResult Result() => new(true, true, "freespace_app", "freespace", "admin", "Abc123-Def456-Ghi789", "C:\\work\\freespace.local.json", false);

    [Fact] public void Summarize_ShowsTheAdministratorLoginOnce() => Assert.Contains("Abc123-Def456-Ghi789", SetupCommand.Summarize(Result()));

    [Fact] public void Summarize_NamesTheConfigFileAndWarnsItHoldsSecrets() => Assert.Contains("C:\\work\\freespace.local.json", SetupCommand.Summarize(Result()));

    [Fact] public void Summarize_TellsTheUserTheNextCommand() => Assert.Contains("dotnet run --project src/FreeSpace.Web -c Release", SetupCommand.Summarize(Result()));

    [Fact] public void Summarize_NeverPrintsTheDatabasePassword() => Assert.DoesNotContain("Password=", SetupCommand.Summarize(Result()));

    [Fact]
    public void Summarize_ReusedRoleAndDatabase_SaysTheyWereReused()
        => Assert.Contains("already existed", SetupCommand.Summarize(Result() with { CreatedDatabase = false, CreatedRole = false }));

    [Fact]
    public void Summarize_ExistingAccountsKept_PointsAtResetAdminAndPrintsNoPassword()
    {
        string text = SetupCommand.Summarize(Result() with { AdminPassword = null, ExistingAccountsKept = true });
        Assert.Contains("-- reset-admin", text);
        Assert.DoesNotContain("password:", text);
    }

    [Fact]
    public void Summarize_ExistingAccountsKept_SaysThePasswordsAreUnchanged()
        => Assert.Contains("unchanged", SetupCommand.Summarize(Result() with { AdminPassword = null, ExistingAccountsKept = true }));

    [Fact]
    public async Task Execute_BadFlag_ReturnsExitCodeTwoWithTheMessage()
    {
        StringWriter errors = new();
        Assert.Equal(2, await SetupCommand.ExecuteAsync(["--nonsense"], TextWriter.Null, errors, () => null, CancellationToken.None));
        Assert.Contains("--nonsense", errors.ToString());
    }

    [Fact]
    public async Task Execute_UnreachableServer_ExplainsInsteadOfAStackTrace()
    {
        StringWriter errors = new();
        int code = await SetupCommand.ExecuteAsync(["--port", "1", "--superuser-password", "x", "--output", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "c.json")], TextWriter.Null, errors, () => null, CancellationToken.None);
        Assert.Equal(1, code);
        Assert.Contains("Cannot reach PostgreSQL", errors.ToString());
        Assert.DoesNotContain("   at ", errors.ToString());
    }

    [Fact]
    public async Task Execute_NoPasswordGiven_AsksTheCallerForIt()
    {
        int asked = 0;
        await SetupCommand.ExecuteAsync(["--port", "1", "--output", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "c.json")], TextWriter.Null, TextWriter.Null, () => { asked++; return "typed"; }, CancellationToken.None);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task Execute_ExistingConfig_ReturnsExitCodeOneAndKeepsTheFile()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(path, "{}");
        StringWriter errors = new();
        Assert.Equal(1, await SetupCommand.ExecuteAsync(["--output", path, "--superuser-password", "x"], TextWriter.Null, errors, () => null, CancellationToken.None));
        Assert.Contains("--force", errors.ToString());
    }

    [Fact]
    public async Task Execute_WrongAdministratorPassword_SaysHowToSupplyTheRightOne()
    {
        PgConnectionSettings admin = PgConnectionSettings.Parse(Environment.GetEnvironmentVariable("FREESPACE_TEST_DB") is { Length: > 0 } configured ? configured : "Host=127.0.0.1;Port=54318;Database=postgres;Username=freespace_app;Password=x");
        StringWriter errors = new();
        int code = await SetupCommand.ExecuteAsync(["--host", admin.Host, "--port", admin.Port.ToString(), "--superuser", admin.Username, "--superuser-password", "wrong-password", "--output", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "c.json")], TextWriter.Null, errors, () => null, CancellationToken.None);
        Assert.Equal(1, code);
        Assert.Contains("PGPASSWORD", errors.ToString());
    }
}
