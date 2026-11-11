using System.Reflection;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

/// <summary>
/// Runs the design-time behaviour script (triggers, constraints, auto-checkout function, reporting views) against the migrated
/// PostgreSQL 18 schema through the project's own wire client, then pokes at schema details the script does not cover.
/// </summary>
public sealed class SchemaBehaviourTests(MigratedDatabaseFixture database) : IClassFixture<MigratedDatabaseFixture>
{
    private sealed record Outcome(IReadOnlyList<(bool Passed, string Name)> Checks, long Passed, long Failed);

    private static string ReadScript()
    {
        Assembly assembly = typeof(SchemaBehaviourTests).Assembly;
        string resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith("schema_behaviour.sql", StringComparison.Ordinal));
        using StreamReader reader = new(assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd();
    }

    private async Task<Outcome> RunScriptAsync()
    {
        await using PgConnection connection = await PgConnection.OpenAsync(database.Settings);
        PgScriptResult script = await connection.RunScriptAsync(ReadScript());
        PgResultSet checks = script.Results.Single(result => result.Columns.Select(column => column.Name).SequenceEqual(["res", "test"]));
        PgResultSet totals = script.Results.Single(result => result.Columns.Select(column => column.Name).SequenceEqual(["passed", "failed"]));
        return new Outcome(checks.Rows.Select(row => (row.GetString("res") == "PASS", row.GetString("test"))).ToList(), totals.Rows[0].GetInt64("passed"), totals.Rows[0].GetInt64("failed"));
    }

    [Fact] public async Task Schema_EveryBehaviourCheck_Passes() => Assert.Equal(0L, (await RunScriptAsync()).Failed);
    [Fact] public async Task Schema_ScriptReportsTwentySixPassingChecks() => Assert.Equal(26L, (await RunScriptAsync()).Passed);
    [Fact] public async Task Schema_NoCheckIsListedAsFailed() => Assert.Equal(string.Empty, string.Join(" | ", (await RunScriptAsync()).Checks.Where(check => !check.Passed).Select(check => check.Name)));
    [Fact] public async Task Schema_ChecksIncludeTheRaceGuardsAndAutoCheckout() { Outcome outcome = await RunScriptAsync(); Assert.True(outcome.Checks.Any(check => check.Name.Contains("occupied room cannot be claimed twice")) && outcome.Checks.Any(check => check.Name.Contains("auto-checkout"))); }

    [Fact]
    public async Task Schema_ScriptRollsBackEverythingItInserted()
    {
        await RunScriptAsync();
        await using PgConnection connection = await PgConnection.OpenAsync(database.Settings);
        Assert.Equal(0L, (await connection.QueryAsync("SELECT (SELECT count(*) FROM users) + (SELECT count(*) FROM rooms) + (SELECT count(*) FROM occupancy_sessions) AS n")).Rows[0].GetInt64("n"));
    }

    [Fact]
    public async Task Schema_PrimaryKeysDefaultToTimeOrderedUuidV7()
    {
        await using PgConnection connection = await PgConnection.OpenAsync(database.Settings);
        await connection.ExecuteAsync("BEGIN");
        PgResultSet inserted = await connection.QueryAsync("INSERT INTO users (user_type, username, password_hash, full_name) VALUES ('ADMIN', 'uuid.probe', 'h', 'Probe') RETURNING uuid_extract_version(user_id) AS version");
        await connection.ExecuteAsync("ROLLBACK");
        Assert.Equal(7, inserted.Rows[0].GetInt32("version"));
    }

    [Fact]
    public async Task Schema_SixPermissionsAreSeeded()
    {
        await using PgConnection connection = await PgConnection.OpenAsync(database.Settings);
        PgResultSet codes = await connection.QueryAsync("SELECT code FROM permissions ORDER BY code");
        Assert.Equal(new[] { "CHECK_IN", "MANAGE_DEVICES", "MANAGE_ROOMS", "MANAGE_USERS", "VIEW_REPORTS", "VIEW_ROOMS" }, codes.Rows.Select(row => row.GetString("code")).ToArray());
    }

    [Fact]
    public async Task Schema_ActiveSessionUniquenessIsEnforcedByPartialIndexes()
    {
        await using PgConnection connection = await PgConnection.OpenAsync(database.Settings);
        PgResultSet indexes = await connection.QueryAsync("SELECT indexname FROM pg_indexes WHERE tablename = 'occupancy_sessions' AND indexdef LIKE '%UNIQUE%' AND indexdef LIKE '%check_out_time IS NULL%' ORDER BY indexname");
        Assert.Equal(new[] { "ux_session_active_instructor", "ux_session_active_room" }, indexes.Rows.Select(row => row.GetString("indexname")).ToArray());
    }

    [Fact]
    public async Task Schema_MigrationBookkeepingRecordsTheInitialSchema()
    {
        await using PgConnection connection = await PgConnection.OpenAsync(database.Settings);
        PgResultSet rows = await connection.QueryAsync("SELECT name FROM schema_migrations WHERE version = 1");
        Assert.Equal("initial_schema", Assert.Single(rows.Rows).GetString("name"));
    }

    [Fact]
    public async Task Schema_RoomStatusViewExposesTheOccupantNameTitleAndCheckInTime()
    {
        await using PgConnection connection = await PgConnection.OpenAsync(database.Settings);
        await connection.ExecuteAsync("BEGIN");
        try
        {
            await connection.ExecuteAsync("INSERT INTO users(user_id,user_type,username,password_hash,full_name) VALUES ('00000000-0000-0000-0000-0000000000a1','INSTRUCTOR','dr.view','h','Dr View')");
            await connection.ExecuteAsync("INSERT INTO instructors(user_id,employee_id,title) VALUES ('00000000-0000-0000-0000-0000000000a1','EV1','DOCTOR')");
            await connection.ExecuteAsync("INSERT INTO rooms(room_id,room_type,code,building,floor,capacity) VALUES ('00000000-0000-0000-0000-0000000000c1','LAB','LV1','Main',1,30)");
            await connection.ExecuteAsync("INSERT INTO labs(room_id) VALUES ('00000000-0000-0000-0000-0000000000c1')");
            await connection.ExecuteAsync("INSERT INTO devices(device_id,instructor_id,public_key,key_algorithm,key_fingerprint,status,approved_at) VALUES ('00000000-0000-0000-0000-0000000000d1','00000000-0000-0000-0000-0000000000a1','pk','ECDSA_P256',repeat('a',64),'APPROVED',now())");
            await connection.ExecuteAsync("INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,expected_end_time) VALUES ('00000000-0000-0000-0000-0000000000c1','00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-0000000000d1', now() + interval '1 hour')");
            PgRow row = (await connection.QueryAsync("SELECT occupied_by_name, occupied_by_title::text AS title, occupied_since IS NOT NULL AS has_since FROM v_room_status WHERE code = 'LV1'")).Rows[0];
            Assert.Equal("Dr View", row.GetString("occupied_by_name"));
            Assert.Equal("DOCTOR", row.GetString("title"));
            Assert.True(row.GetBoolean("has_since"));
        }
        finally
        {
            await connection.ExecuteAsync("ROLLBACK");
        }
    }
}
