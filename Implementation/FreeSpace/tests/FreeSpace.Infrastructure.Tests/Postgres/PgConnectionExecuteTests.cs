using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgConnectionExecuteTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync() => PgConnection.OpenAsync(database.Settings);

    [Fact]
    public async Task Execute_InsertOfThreeRows_ReportsThree()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_insert (n int)");
        Assert.Equal(3, await connection.ExecuteAsync("INSERT INTO exec_insert SELECT generate_series(1, 3)"));
    }

    [Fact]
    public async Task Execute_UpdateTouchingTwoRows_ReportsTwo()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_update (n int)");
        await connection.ExecuteAsync("INSERT INTO exec_update SELECT generate_series(1, 5)");
        Assert.Equal(2, await connection.ExecuteAsync("UPDATE exec_update SET n = n + 100 WHERE n > $1", [3]));
    }

    [Fact]
    public async Task Execute_DeleteMatchingNothing_ReportsZero()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_delete (n int)");
        Assert.Equal(0, await connection.ExecuteAsync("DELETE FROM exec_delete WHERE n = $1", [1]));
    }

    [Fact]
    public async Task Execute_DdlStatement_ReportsZero()
    {
        await using PgConnection connection = await OpenAsync();
        Assert.Equal(0, await connection.ExecuteAsync("CREATE TABLE exec_ddl (n int)"));
    }

    [Fact]
    public async Task Execute_UniqueViolation_ExposesTheConstraintName()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_unique (code text CONSTRAINT uq_exec_unique_code UNIQUE)");
        await connection.ExecuteAsync("INSERT INTO exec_unique VALUES ('A')");
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.ExecuteAsync("INSERT INTO exec_unique VALUES ('A')"));
        Assert.True(error.IsUniqueViolation);
        Assert.Equal("uq_exec_unique_code", error.ConstraintName);
        Assert.Equal("exec_unique", error.TableName);
    }

    [Fact]
    public async Task Execute_ForeignKeyViolation_IsFlagged()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_parent (id int PRIMARY KEY)");
        await connection.ExecuteAsync("CREATE TABLE exec_child (parent_id int REFERENCES exec_parent (id))");
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.ExecuteAsync("INSERT INTO exec_child VALUES (99)"));
        Assert.True(error.IsForeignKeyViolation);
    }

    [Fact]
    public async Task Execute_CheckViolation_HasTheCheckSqlState()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_check (n int CHECK (n > 0))");
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.ExecuteAsync("INSERT INTO exec_check VALUES (0)"));
        Assert.Equal(PgSqlStates.CheckViolation, error.SqlState);
    }

    [Fact]
    public async Task Execute_NotNullViolation_HasTheNotNullSqlState()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_notnull (n int NOT NULL)");
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.ExecuteAsync("INSERT INTO exec_notnull VALUES ($1)", [null]));
        Assert.Equal(PgSqlStates.NotNullViolation, error.SqlState);
    }

    [Fact]
    public async Task Execute_InsertReturning_ProducesRowsThroughQueryAsync()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_returning (id int GENERATED ALWAYS AS IDENTITY, label text)");
        PgResultSet result = await connection.QueryAsync("INSERT INTO exec_returning (label) VALUES ($1) RETURNING id", ["first"]);
        Assert.Equal(1, result.Rows[0].GetInt32("id"));
        Assert.Equal(1, result.RowsAffected);
    }

    [Fact]
    public async Task Execute_NullAndDbNullParameters_AreBothSqlNull()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE exec_nulls (a text, b text)");
        await connection.ExecuteAsync("INSERT INTO exec_nulls VALUES ($1, $2)", [null, DBNull.Value]);
        PgResultSet result = await connection.QueryAsync("SELECT a IS NULL AS a_null, b IS NULL AS b_null FROM exec_nulls");
        Assert.True(result.Rows[0].GetBoolean("a_null"));
        Assert.True(result.Rows[0].GetBoolean("b_null"));
    }
}

public sealed class PgConnectionScriptTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync() => PgConnection.OpenAsync(database.Settings);

    [Fact]
    public async Task RunScript_TwoSelects_ReturnOneResultEach()
    {
        await using PgConnection connection = await OpenAsync();
        PgScriptResult script = await connection.RunScriptAsync("SELECT 1 AS a; SELECT 'x'::text AS b, 2 AS c");
        Assert.Equal(2, script.Results.Count);
        Assert.Equal(1, script.Results[0].Rows[0].GetInt32("a"));
        Assert.Equal("x", script.Results[1].Rows[0].GetString("b"));
    }

    [Fact]
    public async Task RunScript_RaiseNotice_IsCollected()
    {
        await using PgConnection connection = await OpenAsync();
        PgScriptResult script = await connection.RunScriptAsync("DO $$ BEGIN RAISE NOTICE 'PASS %', 7; END $$;");
        Assert.Equal("PASS 7", Assert.Single(script.Notices));
    }

    [Fact]
    public async Task RunScript_Failure_RollsBackTheWholeImplicitTransaction()
    {
        await using PgConnection connection = await OpenAsync();
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.RunScriptAsync("CREATE TABLE script_atomic (n int); SELECT 1/0;"));
        Assert.Equal("22012", error.SqlState);
        PgResultSet exists = await connection.QueryAsync("SELECT to_regclass('script_atomic') IS NULL AS missing");
        Assert.True(exists.Rows[0].GetBoolean("missing"));
    }

    [Fact]
    public async Task RunScript_ExplicitTransaction_CommitsItsWork()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.RunScriptAsync("BEGIN; CREATE TABLE script_commit (n int); INSERT INTO script_commit VALUES (1); COMMIT;");
        Assert.Equal(1L, (await connection.QueryAsync("SELECT count(*) AS n FROM script_commit")).Rows[0].GetInt64("n"));
    }

    [Fact]
    public async Task RunScript_EmptyScript_ReturnsNoResults()
    {
        await using PgConnection connection = await OpenAsync();
        PgScriptResult script = await connection.RunScriptAsync(string.Empty);
        Assert.Equal(1, script.Results.Count);   // the server answers an empty query string with EmptyQueryResponse
        Assert.Empty(script.Results[0].Rows);
    }

    [Fact]
    public async Task RunScript_NoticesAreResetBetweenRuns()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.RunScriptAsync("DO $$ BEGIN RAISE NOTICE 'first'; END $$;");
        PgScriptResult second = await connection.RunScriptAsync("SELECT 1");
        Assert.Empty(second.Notices);
    }

    [Fact]
    public async Task RunScript_SemicolonInsideAStringLiteral_DoesNotSplitTheStatement()
    {
        await using PgConnection connection = await OpenAsync();
        PgScriptResult script = await connection.RunScriptAsync("SELECT 'a;b' AS value");
        Assert.Equal("a;b", Assert.Single(script.Results).Rows[0].GetString("value"));
    }

    [Fact]
    public async Task RunScript_UnfinishedExplicitTransactionAfterAnError_ReportsFailedStatus()
    {
        await using PgConnection connection = await OpenAsync();
        await Assert.ThrowsAsync<PgException>(() => connection.RunScriptAsync("BEGIN; SELECT 1/0; COMMIT;"));
        Assert.Equal(PgTransactionStatus.Failed, connection.TransactionStatus);
        await connection.ExecuteAsync("ROLLBACK");
    }

    [Fact]
    public async Task RunScript_MultipleNotices_KeepTheirOrder()
    {
        await using PgConnection connection = await OpenAsync();
        PgScriptResult script = await connection.RunScriptAsync("DO $$ BEGIN RAISE NOTICE 'one'; RAISE NOTICE 'two'; RAISE NOTICE 'three'; END $$;");
        Assert.Equal(new[] { "one", "two", "three" }, script.Notices.ToArray());
    }

    [Fact]
    public async Task RunScript_NulCharacterInTheSql_IsRejectedBeforeSendingAndTheConnectionSurvives()
    {
        await using PgConnection connection = await OpenAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => connection.RunScriptAsync("SELECT 1;\0SELECT 2"));
        Assert.False(connection.IsBroken);
        Assert.Equal(1, (await connection.QueryAsync("SELECT 1 AS one")).Rows[0].GetInt32("one"));
    }
}
