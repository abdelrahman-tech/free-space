using System.Diagnostics;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgConnectionTimeoutTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(300);

    private Task<PgConnection> OpenAsync(TimeSpan? commandTimeout = null) => PgConnection.OpenAsync(database.Settings with { CommandTimeout = commandTimeout ?? ShortTimeout });

    [Fact]
    public async Task Timeout_SlowQuery_ThrowsTimeoutExceptionPromptly()
    {
        await using PgConnection connection = await OpenAsync();
        Stopwatch clock = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => connection.QueryAsync("SELECT pg_sleep(10)"));
        Assert.InRange(clock.Elapsed, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task Timeout_MarksTheConnectionBroken()
    {
        await using PgConnection connection = await OpenAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => connection.QueryAsync("SELECT pg_sleep(10)"));
        Assert.True(connection.IsBroken);
    }

    [Fact]
    public async Task Timeout_BrokenConnection_RefusesFurtherCommands()
    {
        await using PgConnection connection = await OpenAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => connection.QueryAsync("SELECT pg_sleep(10)"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.QueryAsync("SELECT 1"));
    }

    [Fact]
    public async Task Timeout_QueryFasterThanTheLimit_Succeeds()
    {
        await using PgConnection connection = await OpenAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, (await connection.QueryAsync("SELECT 1 AS one")).Rows[0].GetInt32("one"));
        Assert.False(connection.IsBroken);
    }

    [Fact]
    public async Task Timeout_TheServerSideQueryIsReallyCancelled()
    {
        await using PgConnection connection = await OpenAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => connection.QueryAsync("SELECT pg_sleep(30), 'marker_cancel_probe_91'"));
        await using PgConnection observer = await PgConnection.OpenAsync(database.Settings);
        long stillRunning = 1;
        for (int attempt = 0; attempt < 30 && stillRunning > 0; attempt++)
        {
            await Task.Delay(100);
            stillRunning = (await observer.QueryAsync("SELECT count(*) AS n FROM pg_stat_activity WHERE state = 'active' AND query LIKE '%marker_cancel_probe_91%' AND pid <> pg_backend_pid()")).Rows[0].GetInt64("n");
        }
        Assert.Equal(0L, stillRunning);
    }

    [Fact]
    public async Task Timeout_CallerCancellation_SurfacesAsCancellationNotTimeout()
    {
        await using PgConnection connection = await OpenAsync(TimeSpan.FromSeconds(30));
        using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(200));
        Exception? thrown = null;
        try { await connection.QueryAsync("SELECT pg_sleep(10)", null, cancel.Token); }
        catch (Exception error) { thrown = error; }
        Assert.True(thrown is OperationCanceledException, "Expected cancellation but got " + thrown?.GetType().Name);
        Assert.True(connection.IsBroken);
    }

    [Fact]
    public async Task Timeout_AlreadyCancelledToken_NeverReachesTheServer()
    {
        await using PgConnection connection = await OpenAsync(TimeSpan.FromSeconds(30));
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        Exception? thrown = null;
        try { await connection.QueryAsync("SELECT 1", null, cancelled.Token); }
        catch (Exception error) { thrown = error; }
        Assert.True(thrown is OperationCanceledException);
        Assert.False(connection.IsBroken);   // nothing was sent, so the stream is still in sync and the connection reusable
        Assert.Equal(1, (await connection.QueryAsync("SELECT 1 AS one")).Rows[0].GetInt32("one"));
    }

    [Fact]
    public async Task Timeout_AlsoAppliesToScripts()
    {
        await using PgConnection connection = await OpenAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => connection.RunScriptAsync("SELECT 1; SELECT pg_sleep(10);"));
        Assert.True(connection.IsBroken);
    }
}

public sealed class PgConnectionConcurrencyTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync() => PgConnection.OpenAsync(database.Settings);

    [Fact]
    public async Task Concurrent_SecondCommandWhileTheFirstRuns_IsRejected()
    {
        await using PgConnection connection = await OpenAsync();
        Task<PgResultSet> first = connection.QueryAsync("SELECT pg_sleep(0.5)");
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.QueryAsync("SELECT 1"));
        await first;
    }

    [Fact]
    public async Task Concurrent_TheRejectedAttemptDoesNotDisturbTheRunningCommand()
    {
        await using PgConnection connection = await OpenAsync();
        Task<PgResultSet> first = connection.QueryAsync("SELECT pg_sleep(0.4), 7 AS value");
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.QueryAsync("SELECT 1"));
        Assert.Equal(7, (await first).Rows[0].GetInt32("value"));
        Assert.False(connection.IsBroken);
    }

    [Fact]
    public async Task Concurrent_AfterTheFirstFinishes_TheConnectionAcceptsCommandsAgain()
    {
        await using PgConnection connection = await OpenAsync();
        Task<PgResultSet> first = connection.QueryAsync("SELECT pg_sleep(0.2)");
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.QueryAsync("SELECT 1"));
        await first;
        Assert.Equal(2, (await connection.QueryAsync("SELECT 2 AS two")).Rows[0].GetInt32("two"));
    }

    [Fact]
    public async Task Concurrent_EightSimultaneousAttempts_LetExactlyOneThrough()
    {
        await using PgConnection connection = await OpenAsync();
        Task<bool>[] attempts = Enumerable.Range(0, 8).Select(async _ =>
        {
            try { await connection.QueryAsync("SELECT pg_sleep(0.3)"); return true; }
            catch (InvalidOperationException) { return false; }
        }).ToArray();
        bool[] outcomes = await Task.WhenAll(attempts);
        Assert.Equal(1, outcomes.Count(won => won));
    }

    [Fact]
    public async Task Concurrent_ManySequentialCommands_AllSucceed()
    {
        await using PgConnection connection = await OpenAsync();
        for (int index = 0; index < 200; index++)
            Assert.Equal(index, (await connection.QueryAsync("SELECT $1::int AS value", [index])).Rows[0].GetInt32("value"));
    }

    [Fact]
    public async Task Concurrent_ScriptWhileAQueryRuns_IsAlsoRejected()
    {
        await using PgConnection connection = await OpenAsync();
        Task<PgResultSet> first = connection.QueryAsync("SELECT pg_sleep(0.3)");
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.RunScriptAsync("SELECT 1"));
        await first;
    }
}

public sealed class PgConnectionDisposeTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync() => PgConnection.OpenAsync(database.Settings);

    [Fact]
    public async Task Dispose_ThenQuery_ThrowsObjectDisposed()
    {
        PgConnection connection = await OpenAsync();
        await connection.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.QueryAsync("SELECT 1"));
    }

    [Fact]
    public async Task Dispose_Twice_IsHarmless()
    {
        PgConnection connection = await OpenAsync();
        await connection.DisposeAsync();
        await connection.DisposeAsync();
        Assert.True(connection.IsBroken);
    }

    [Fact]
    public async Task Dispose_MakesTheServerBackendDisappear()
    {
        PgConnection connection = await OpenAsync();
        int pid = connection.ProcessId;
        await connection.DisposeAsync();
        await using PgConnection observer = await OpenAsync();
        long alive = 1;
        for (int attempt = 0; attempt < 30 && alive > 0; attempt++)
        {
            await Task.Delay(100);
            alive = (await observer.QueryAsync("SELECT count(*) AS n FROM pg_stat_activity WHERE pid = $1", [pid])).Rows[0].GetInt64("n");
        }
        Assert.Equal(0L, alive);
    }

    [Fact]
    public async Task Dispose_OfABrokenConnection_DoesNotThrow()
    {
        PgConnection connection = await PgConnection.OpenAsync(database.Settings with { CommandTimeout = TimeSpan.FromMilliseconds(200) });
        await Assert.ThrowsAsync<TimeoutException>(() => connection.QueryAsync("SELECT pg_sleep(10)"));
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task Dispose_WhileInsideATransaction_RollsBackOnTheServer()
    {
        await using PgConnection setup = await OpenAsync();
        await setup.ExecuteAsync("CREATE TABLE dispose_tx (n int)");
        PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("BEGIN");
        await connection.ExecuteAsync("INSERT INTO dispose_tx VALUES (1)");
        await connection.DisposeAsync();
        await Task.Delay(200);
        Assert.Equal(0L, (await setup.QueryAsync("SELECT count(*) AS n FROM dispose_tx")).Rows[0].GetInt64("n"));
    }
}

public sealed class PgConnectionTransactionStatusTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync() => PgConnection.OpenAsync(database.Settings);

    [Fact]
    public async Task Transaction_Begin_ReportsInTransaction()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("BEGIN");
        Assert.Equal(PgTransactionStatus.InTransaction, connection.TransactionStatus);
    }

    [Fact]
    public async Task Transaction_Commit_ReturnsToIdle()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("BEGIN");
        await connection.ExecuteAsync("COMMIT");
        Assert.Equal(PgTransactionStatus.Idle, connection.TransactionStatus);
    }

    [Fact]
    public async Task Transaction_Rollback_ReturnsToIdle()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("BEGIN");
        await connection.ExecuteAsync("ROLLBACK");
        Assert.Equal(PgTransactionStatus.Idle, connection.TransactionStatus);
    }

    [Fact]
    public async Task Transaction_FailedStatement_ReportsFailed()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("BEGIN");
        await Assert.ThrowsAsync<PgException>(() => connection.ExecuteAsync("SELECT 1/0"));
        Assert.Equal(PgTransactionStatus.Failed, connection.TransactionStatus);
    }

    [Fact]
    public async Task Transaction_UncommittedWork_IsInvisibleToOtherConnectionsUntilCommit()
    {
        await using PgConnection writer = await OpenAsync();
        await using PgConnection reader = await OpenAsync();
        await writer.ExecuteAsync("CREATE TABLE tx_visibility (n int)");
        await writer.ExecuteAsync("BEGIN");
        await writer.ExecuteAsync("INSERT INTO tx_visibility VALUES (1)");
        Assert.Equal(0L, (await reader.QueryAsync("SELECT count(*) AS n FROM tx_visibility")).Rows[0].GetInt64("n"));
        await writer.ExecuteAsync("COMMIT");
        Assert.Equal(1L, (await reader.QueryAsync("SELECT count(*) AS n FROM tx_visibility")).Rows[0].GetInt64("n"));
    }

    [Fact]
    public async Task Transaction_StatementOutsideABlock_StaysIdle()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("SELECT 1");
        Assert.Equal(PgTransactionStatus.Idle, connection.TransactionStatus);
    }
}
