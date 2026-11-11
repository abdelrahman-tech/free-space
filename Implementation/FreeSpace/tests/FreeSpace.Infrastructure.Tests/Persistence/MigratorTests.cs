using FreeSpace.Infrastructure.Persistence;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public sealed class MigratorApplyTests
{
    private static MigrationScript Script(int version, string name, string sql) => MigrationScript.Create($"{version:0000}_{name}.sql", sql);

    private static async Task<long> ScalarCountAsync(PgSettingsHolder holder, string sql) => (await holder.QueryAsync(sql)).Rows[0].GetInt64("n");

    /// <summary>Small helper owning a pool for one temporary database.</summary>
    private sealed class PgSettingsHolder(TemporaryDatabase database) : IAsyncDisposable
    {
        public PgDataSource Source { get; } = new(database.Settings);
        public async Task<PgResultSet> QueryAsync(string sql) { await using PgSession session = await Source.OpenSessionAsync(); return await session.QueryAsync(sql); }
        public ValueTask DisposeAsync() => Source.DisposeAsync();
    }

    [Fact]
    public async Task Migrate_FreshDatabase_AppliesTheEmbeddedSchema()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder holder = new(database);
        MigrationReport report = await new Migrator(holder.Source).MigrateAsync();
        Assert.Equal(MigrationScript.LoadEmbedded().Select(script => script.Version), report.AppliedNow);
        Assert.Equal(0, report.AlreadyApplied);
        Assert.Equal(1L, await ScalarCountAsync(holder, "SELECT count(*) AS n FROM pg_tables WHERE tablename = 'occupancy_sessions'"));
    }

    [Fact]
    public async Task Migrate_SecondRun_IsANoOp()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder holder = new(database);
        Migrator migrator = new(holder.Source);
        await migrator.MigrateAsync();
        MigrationReport second = await migrator.MigrateAsync();
        Assert.Empty(second.AppliedNow);
        Assert.Equal(MigrationScript.LoadEmbedded().Count, second.AlreadyApplied);
    }

    [Fact]
    public async Task Migrate_RecordsNameAndChecksumOfEveryScript()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder holder = new(database);
        MigrationScript script = Script(1, "create_probe", "CREATE TABLE probe (n int);");
        await new Migrator(holder.Source).MigrateAsync([script]);
        PgRow row = (await holder.QueryAsync("SELECT version, name, checksum FROM schema_migrations")).Rows[0];
        Assert.Equal(1, row.GetInt32("version"));
        Assert.Equal("create_probe", row.GetString("name"));
        Assert.Equal(script.Checksum, row.GetString("checksum"));
    }

    [Fact]
    public async Task Migrate_ScriptEditedAfterItWasApplied_IsRejected()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder holder = new(database);
        Migrator migrator = new(holder.Source);
        await migrator.MigrateAsync([Script(1, "create_probe", "CREATE TABLE probe (n int);")]);
        MigrationException error = await Assert.ThrowsAsync<MigrationException>(() => migrator.MigrateAsync([Script(1, "create_probe", "CREATE TABLE probe (n bigint);")]));
        Assert.Contains("modified", error.Message);
    }

    [Fact]
    public async Task Migrate_DatabaseNewerThanTheApplication_IsRejected()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder holder = new(database);
        Migrator migrator = new(holder.Source);
        await migrator.MigrateAsync([Script(1, "one", "CREATE TABLE a (n int);"), Script(2, "two", "CREATE TABLE b (n int);")]);
        MigrationException error = await Assert.ThrowsAsync<MigrationException>(() => migrator.MigrateAsync([Script(1, "one", "CREATE TABLE a (n int);")]));
        Assert.Contains("newer", error.Message);
    }

    [Fact]
    public async Task Migrate_FailingScript_RollsBackItselfAndKeepsEarlierOnes()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder holder = new(database);
        MigrationScript good = Script(1, "good", "CREATE TABLE kept (n int);");
        MigrationScript bad = Script(2, "bad", "CREATE TABLE half_done (n int); SELECT 1/0;");
        await Assert.ThrowsAsync<MigrationException>(() => new Migrator(holder.Source).MigrateAsync([good, bad]));
        Assert.Equal(1L, await ScalarCountAsync(holder, "SELECT count(*) AS n FROM pg_tables WHERE tablename = 'kept'"));
        Assert.Equal(0L, await ScalarCountAsync(holder, "SELECT count(*) AS n FROM pg_tables WHERE tablename = 'half_done'"));
        Assert.Equal(1L, await ScalarCountAsync(holder, "SELECT count(*) AS n FROM schema_migrations"));
    }

    [Fact]
    public async Task Migrate_FailingScript_ReportsTheVersionAndSqlState()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder holder = new(database);
        MigrationException error = await Assert.ThrowsAsync<MigrationException>(() => new Migrator(holder.Source).MigrateAsync([Script(1, "bad", "SELECT 1/0;")]));
        Assert.Contains("Migration 1", error.Message);
        Assert.Contains("22012", error.Message);
        Assert.NotNull(error.InnerException);
    }

    [Fact]
    public async Task Migrate_FixedScriptAfterAFailure_CanBeAppliedOnTheNextRun()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder holder = new(database);
        Migrator migrator = new(holder.Source);
        await Assert.ThrowsAsync<MigrationException>(() => migrator.MigrateAsync([Script(1, "flaky", "SELECT 1/0;")]));
        MigrationReport report = await migrator.MigrateAsync([Script(1, "flaky", "SELECT 1;")]);
        Assert.Equal(new[] { 1 }, report.AppliedNow.ToArray());
    }

    [Fact]
    public async Task Migrate_TwoMigratorsAtOnce_ApplyEachScriptExactlyOnce()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgSettingsHolder first = new(database);
        await using PgSettingsHolder second = new(database);
        MigrationScript slow = Script(1, "slow", "CREATE TABLE concurrent_probe (n int); SELECT pg_sleep(0.5);");
        MigrationReport[] reports = await Task.WhenAll(new Migrator(first.Source).MigrateAsync([slow]), new Migrator(second.Source).MigrateAsync([slow]));
        Assert.Equal(1, reports.Sum(report => report.AppliedNow.Count));
        Assert.Equal(1L, await ScalarCountAsync(first, "SELECT count(*) AS n FROM schema_migrations"));
    }
}

public sealed class MigratorEdgeCaseTests
{
    private static MigrationScript Script(int version, string name, string sql) => MigrationScript.Create($"{version:0000}_{name}.sql", sql);

    [Fact]
    public async Task Migrate_NewScriptAfterTheFirstRun_AppliesOnlyTheNewOne()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        Migrator migrator = new(source);
        await migrator.MigrateAsync([Script(1, "one", "CREATE TABLE a (n int);")]);
        MigrationReport report = await migrator.MigrateAsync([Script(1, "one", "CREATE TABLE a (n int);"), Script(2, "two", "CREATE TABLE b (n int);")]);
        Assert.Equal(new[] { 2 }, report.AppliedNow.ToArray());
        Assert.Equal(1, report.AlreadyApplied);
    }

    [Fact]
    public async Task Migrate_DuplicateVersions_AreRejected()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        await Assert.ThrowsAsync<MigrationException>(() => new Migrator(source).MigrateAsync([Script(1, "a", "SELECT 1;"), Script(1, "b", "SELECT 2;")]));
    }

    [Fact]
    public async Task Migrate_ScriptsOutOfOrder_AreRejected()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        await Assert.ThrowsAsync<MigrationException>(() => new Migrator(source).MigrateAsync([Script(2, "b", "SELECT 2;"), Script(1, "a", "SELECT 1;")]));
    }

    [Fact]
    public async Task Migrate_AdvisoryLock_IsReleasedAfterASuccessfulRun()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        await new Migrator(source).MigrateAsync([Script(1, "one", "SELECT 1;")]);
        await using PgSession session = await source.OpenSessionAsync();
        Assert.Equal(0L, (await session.QueryAsync("SELECT count(*) AS n FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())")).Rows[0].GetInt64("n"));
    }

    [Fact]
    public async Task Migrate_AdvisoryLock_IsReleasedAfterAFailedRun()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        await Assert.ThrowsAsync<MigrationException>(() => new Migrator(source).MigrateAsync([Script(1, "bad", "SELECT 1/0;")]));
        await using PgSession session = await source.OpenSessionAsync();
        Assert.Equal(0L, (await session.QueryAsync("SELECT count(*) AS n FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())")).Rows[0].GetInt64("n"));
    }

    [Fact]
    public async Task Migrate_NullScripts_Throws()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        await Assert.ThrowsAsync<ArgumentNullException>(() => new Migrator(source).MigrateAsync(null!));
    }

    [Fact]
    public async Task Migrate_ScriptWithFunctionsAndDollarQuotes_AppliesIntact()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        await new Migrator(source).MigrateAsync([Script(1, "func", "CREATE FUNCTION answer() RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN 42; END $$;")]);
        await using PgSession session = await source.OpenSessionAsync();
        Assert.Equal(42, (await session.QueryAsync("SELECT answer() AS n")).Rows[0].GetInt32("n"));
    }

    [Fact]
    public async Task Migrate_AlreadyCancelledToken_ThrowsCancellation()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        Exception? thrown = null;
        try { await new Migrator(source).MigrateAsync([Script(1, "one", "SELECT 1;")], cancelled.Token); }
        catch (Exception error) { thrown = error; }
        Assert.True(thrown is OperationCanceledException, "Expected cancellation but got " + thrown?.GetType().Name);
    }

    [Fact]
    public async Task Migrate_GapInVersions_IsRejectedBeforeTouchingTheDatabase()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        await Assert.ThrowsAsync<MigrationException>(() => new Migrator(source).MigrateAsync([Script(1, "one", "SELECT 1;"), Script(3, "three", "SELECT 1;")]));
        Assert.Equal(0L, await CountTablesAsync(source, "schema_migrations"));
    }

    [Fact]
    public async Task Migrate_EmptyScriptList_OnlyCreatesTheBookkeepingTable()
    {
        await using TemporaryDatabase database = await TemporaryDatabase.CreateAsync();
        await using PgDataSource source = new(database.Settings);
        MigrationReport report = await new Migrator(source).MigrateAsync([]);
        Assert.Empty(report.AppliedNow);
        Assert.Equal(1L, await CountTablesAsync(source, "schema_migrations"));
    }

    private static async Task<long> CountTablesAsync(PgDataSource source, string table)
    {
        await using PgSession session = await source.OpenSessionAsync();
        return (await session.QueryAsync("SELECT count(*) AS n FROM pg_tables WHERE tablename = $1", [table])).Rows[0].GetInt64("n");
    }
}
