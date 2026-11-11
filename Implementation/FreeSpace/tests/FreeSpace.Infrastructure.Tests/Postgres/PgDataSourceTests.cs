using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgDataSourceOpenSessionTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private PgDataSource Create(Func<PgConnectionSettings, PgConnectionSettings>? customise = null) => new(customise?.Invoke(database.Settings) ?? database.Settings);

    private static async Task<int> BackendPidAsync(PgSession session) => (await session.QueryAsync("SELECT pg_backend_pid() AS pid")).Rows[0].GetInt32("pid");

    [Fact]
    public async Task OpenSession_ReturnsAUsableSession()
    {
        await using PgDataSource source = Create();
        await using PgSession session = await source.OpenSessionAsync();
        Assert.Equal(1, (await session.QueryAsync("SELECT 1 AS one")).Rows[0].GetInt32("one"));
    }

    [Fact]
    public async Task OpenSession_SequentialLeases_ReuseTheSameBackend()
    {
        await using PgDataSource source = Create();
        int first, second;
        await using (PgSession session = await source.OpenSessionAsync()) first = await BackendPidAsync(session);
        Assert.Equal(1, source.IdleCount);
        await using (PgSession session = await source.OpenSessionAsync()) second = await BackendPidAsync(session);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task OpenSession_ConcurrentLeases_UseDistinctBackends()
    {
        await using PgDataSource source = Create();
        await using PgSession one = await source.OpenSessionAsync();
        await using PgSession two = await source.OpenSessionAsync();
        Assert.NotEqual(await BackendPidAsync(one), await BackendPidAsync(two));
    }

    [Fact]
    public async Task OpenSession_PoolExhausted_ThrowsTimeoutAfterTheConnectionTimeout()
    {
        await using PgDataSource source = Create(settings => settings with { MaximumPoolSize = 1, ConnectionTimeout = TimeSpan.FromMilliseconds(400) });
        await using PgSession held = await source.OpenSessionAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => source.OpenSessionAsync());
    }

    [Fact]
    public async Task OpenSession_WaiterProceedsAsSoonAsASessionIsReleased()
    {
        await using PgDataSource source = Create(settings => settings with { MaximumPoolSize = 1, ConnectionTimeout = TimeSpan.FromSeconds(5) });
        PgSession held = await source.OpenSessionAsync();
        Task<PgSession> waiter = source.OpenSessionAsync();
        await Task.Delay(200);
        Assert.False(waiter.IsCompleted);
        await held.DisposeAsync();
        await using PgSession acquired = await waiter;
        Assert.Equal(1, (await acquired.QueryAsync("SELECT 1 AS one")).Rows[0].GetInt32("one"));
    }

    [Fact]
    public async Task OpenSession_CancelledWhileWaiting_ThrowsCancellation()
    {
        await using PgDataSource source = Create(settings => settings with { MaximumPoolSize = 1, ConnectionTimeout = TimeSpan.FromSeconds(10) });
        await using PgSession held = await source.OpenSessionAsync();
        using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(200));
        Exception? thrown = null;
        try { await source.OpenSessionAsync(cancel.Token); }
        catch (Exception error) { thrown = error; }
        Assert.True(thrown is OperationCanceledException, "Expected cancellation but got " + thrown?.GetType().Name);
    }

    [Fact]
    public async Task OpenSession_AfterDisposeOfTheDataSource_ThrowsObjectDisposed()
    {
        PgDataSource source = Create();
        await source.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => source.OpenSessionAsync());
    }

    [Fact]
    public async Task OpenSession_FailedConnectionAttempt_ReleasesItsSlot()
    {
        await using PgDataSource source = Create(settings => settings with { Password = "wrong", MaximumPoolSize = 1, ConnectionTimeout = TimeSpan.FromSeconds(3) });
        await Assert.ThrowsAsync<PgException>(() => source.OpenSessionAsync());
        await Assert.ThrowsAsync<PgException>(() => source.OpenSessionAsync());   // would be a TimeoutException if the first failure leaked the slot
    }

    [Fact]
    public async Task OpenSession_ManyParallelWorkersOnASmallPool_NeverExceedTheLimit()
    {
        await using PgDataSource source = Create(settings => settings with { MaximumPoolSize = 3 });
        int concurrent = 0, peak = 0;
        Task[] workers = Enumerable.Range(0, 12).Select(async _ =>
        {
            await using PgSession session = await source.OpenSessionAsync();
            int now = Interlocked.Increment(ref concurrent);
            int seen;
            while ((seen = Volatile.Read(ref peak)) < now && Interlocked.CompareExchange(ref peak, now, seen) != seen) { }
            await session.QueryAsync("SELECT pg_sleep(0.05)");
            Interlocked.Decrement(ref concurrent);
        }).ToArray();
        await Task.WhenAll(workers);
        Assert.InRange(peak, 1, 3);
    }
}

public sealed class PgDataSourceConstructionTests
{
    private const string Valid = "Host=127.0.0.1;Port=54318;Database=postgres;Username=u;Password=p";

    [Fact] public void Constructor_NullSettings_Throws() => Assert.Throws<ArgumentNullException>(() => new PgDataSource(null!));
    [Fact] public void Constructor_PoolSizeZero_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => new PgDataSource(PgConnectionSettings.Parse(Valid) with { MaximumPoolSize = 0 }));
    [Fact] public void Constructor_NegativePoolSize_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => new PgDataSource(PgConnectionSettings.Parse(Valid) with { MaximumPoolSize = -1 }));
    [Fact] public void Constructor_PoolSizeOne_IsAccepted() => Assert.Equal(1, new PgDataSource(PgConnectionSettings.Parse(Valid) with { MaximumPoolSize = 1 }).Settings.MaximumPoolSize);
    [Fact] public void Constructor_OpensNoConnectionsEagerly() => Assert.Equal(0, new PgDataSource(PgConnectionSettings.Parse(Valid)).IdleCount);

    [Fact] public void FromConnectionString_ValidString_ExposesTheParsedSettings() => Assert.Equal("postgres", PgDataSource.FromConnectionString(Valid).Settings.Database);
    [Fact] public void FromConnectionString_Null_Throws() => Assert.Throws<FreeSpace.Domain.Common.DomainValidationException>(() => PgDataSource.FromConnectionString(null!));
    [Fact] public void FromConnectionString_MissingPassword_Throws() => Assert.Throws<FreeSpace.Domain.Common.DomainValidationException>(() => PgDataSource.FromConnectionString("Host=h;Database=d;Username=u"));
    [Fact] public void FromConnectionString_UnknownOption_Throws() => Assert.Throws<FreeSpace.Domain.Common.DomainValidationException>(() => PgDataSource.FromConnectionString(Valid + ";Bogus=1"));
    [Fact] public void FromConnectionString_AppliesTheConfiguredPoolSize() => Assert.Equal(7, PgDataSource.FromConnectionString(Valid + ";Maximum Pool Size=7").Settings.MaximumPoolSize);
}

public sealed class PgDataSourceReturnTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private PgDataSource Create(Func<PgConnectionSettings, PgConnectionSettings>? customise = null) => new(customise?.Invoke(database.Settings) ?? database.Settings);

    private static async Task<int> BackendPidAsync(PgSession session) => (await session.QueryAsync("SELECT pg_backend_pid() AS pid")).Rows[0].GetInt32("pid");

    [Fact]
    public async Task Return_SessionLeftInsideATransaction_IsRolledBackBeforeReuse()
    {
        await using PgDataSource source = Create(settings => settings with { MaximumPoolSize = 1 });
        await using (PgSession setup = await source.OpenSessionAsync()) await setup.ExecuteAsync("CREATE TABLE return_probe (n int)");
        await using (PgSession leaky = await source.OpenSessionAsync())
        {
            await leaky.ExecuteAsync("BEGIN");
            await leaky.ExecuteAsync("INSERT INTO return_probe VALUES (1)");
        }
        await using PgSession next = await source.OpenSessionAsync();
        Assert.Equal(PgTransactionStatus.Idle, next.TransactionStatus);
        Assert.Equal(0L, (await next.QueryAsync("SELECT count(*) AS n FROM return_probe")).Rows[0].GetInt64("n"));
    }

    [Fact]
    public async Task Return_SessionInAFailedTransaction_IsResetAndReused()
    {
        await using PgDataSource source = Create(settings => settings with { MaximumPoolSize = 1 });
        int first;
        await using (PgSession broken = await source.OpenSessionAsync())
        {
            first = await BackendPidAsync(broken);
            await broken.ExecuteAsync("BEGIN");
            await Assert.ThrowsAsync<PgException>(() => broken.ExecuteAsync("SELECT 1/0"));
        }
        await using PgSession next = await source.OpenSessionAsync();
        Assert.Equal(first, await BackendPidAsync(next));
        Assert.Equal(PgTransactionStatus.Idle, next.TransactionStatus);
    }

    [Fact]
    public async Task Return_ConnectionBrokenByATimeout_IsDiscardedNotReused()
    {
        await using PgDataSource source = Create(settings => settings with { MaximumPoolSize = 1, CommandTimeout = TimeSpan.FromMilliseconds(300) });
        int first;
        await using (PgSession session = await source.OpenSessionAsync())
        {
            first = await BackendPidAsync(session);
            await Assert.ThrowsAsync<TimeoutException>(() => session.QueryAsync("SELECT pg_sleep(10)"));
        }
        Assert.Equal(0, source.IdleCount);
        await using PgSession next = await source.OpenSessionAsync();
        Assert.NotEqual(first, await BackendPidAsync(next));
    }

    [Fact]
    public async Task Return_ConnectionIdleLongerThanTheLifetime_IsReplaced()
    {
        await using PgDataSource source = Create(settings => settings with { ConnectionIdleLifetime = TimeSpan.FromMilliseconds(150) });
        int first;
        await using (PgSession session = await source.OpenSessionAsync()) first = await BackendPidAsync(session);
        await Task.Delay(400);
        await using PgSession next = await source.OpenSessionAsync();
        Assert.NotEqual(first, await BackendPidAsync(next));
    }

    [Fact]
    public async Task Return_ConnectionWithinTheLifetime_IsReused()
    {
        await using PgDataSource source = Create(settings => settings with { ConnectionIdleLifetime = TimeSpan.FromSeconds(60) });
        int first;
        await using (PgSession session = await source.OpenSessionAsync()) first = await BackendPidAsync(session);
        await using PgSession next = await source.OpenSessionAsync();
        Assert.Equal(first, await BackendPidAsync(next));
    }

    [Fact]
    public async Task Return_SessionReleasedAfterTheDataSourceWasDisposed_ClosesItsConnection()
    {
        PgDataSource source = Create();
        PgSession session = await source.OpenSessionAsync();
        int pid = await BackendPidAsync(session);
        await source.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal(0, source.IdleCount);
        await using PgConnection observer = await PgConnection.OpenAsync(database.Settings);
        long alive = 1;
        for (int attempt = 0; attempt < 30 && alive > 0; attempt++)
        {
            await Task.Delay(100);
            alive = (await observer.QueryAsync("SELECT count(*) AS n FROM pg_stat_activity WHERE pid = $1", [pid])).Rows[0].GetInt64("n");
        }
        Assert.Equal(0L, alive);
    }

    [Fact]
    public async Task Return_DisposingTheDataSource_ClosesIdleConnections()
    {
        PgDataSource source = Create();
        await using (PgSession first = await source.OpenSessionAsync())
        await using (PgSession second = await source.OpenSessionAsync()) { }
        Assert.Equal(2, source.IdleCount);
        await source.DisposeAsync();
        Assert.Equal(0, source.IdleCount);
    }

    [Fact]
    public async Task Return_DisposingTheDataSourceTwice_IsHarmless()
    {
        PgDataSource source = Create();
        await source.DisposeAsync();
        await source.DisposeAsync();
    }

    [Fact]
    public async Task Return_ReleasedSlot_AllowsTheNextWaiterEvenAfterAFailure()
    {
        await using PgDataSource source = Create(settings => settings with { MaximumPoolSize = 1, CommandTimeout = TimeSpan.FromMilliseconds(200) });
        await using (PgSession session = await source.OpenSessionAsync())
            await Assert.ThrowsAsync<TimeoutException>(() => session.QueryAsync("SELECT pg_sleep(10)"));
        await using PgSession next = await source.OpenSessionAsync();
        Assert.Equal(1, (await next.QueryAsync("SELECT 1 AS one")).Rows[0].GetInt32("one"));
    }
}

public sealed class PgSessionTransactionTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private PgDataSource Create() => new(database.Settings with { MaximumPoolSize = 4 });

    private static async Task<long> CountAsync(PgSession session, string table) => (await session.QueryAsync($"SELECT count(*) AS n FROM {table}")).Rows[0].GetInt64("n");

    [Fact]
    public async Task InTransaction_SuccessfulWork_IsCommittedAndTheResultReturned()
    {
        await using PgDataSource source = Create();
        await using PgSession session = await source.OpenSessionAsync();
        await session.ExecuteAsync("CREATE TABLE tx_commit (n int)");
        int result = await session.InTransactionAsync(async () => { await session.ExecuteAsync("INSERT INTO tx_commit VALUES (1)"); return 42; });
        Assert.Equal(42, result);
        Assert.Equal(PgTransactionStatus.Idle, session.TransactionStatus);
        Assert.Equal(1L, await CountAsync(session, "tx_commit"));
    }

    [Fact]
    public async Task InTransaction_ExceptionInTheWork_RollsBackAndRethrowsTheSameException()
    {
        await using PgDataSource source = Create();
        await using PgSession session = await source.OpenSessionAsync();
        await session.ExecuteAsync("CREATE TABLE tx_rollback (n int)");
        InvalidOperationException marker = new("boom");
        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InTransactionAsync<int>(async () =>
        {
            await session.ExecuteAsync("INSERT INTO tx_rollback VALUES (1)");
            throw marker;
        }));
        Assert.Same(marker, thrown);
        Assert.Equal(0L, await CountAsync(session, "tx_rollback"));
        Assert.Equal(PgTransactionStatus.Idle, session.TransactionStatus);
    }

    [Fact]
    public async Task InTransaction_SqlErrorInTheWork_RollsBackEarlierStatements()
    {
        await using PgDataSource source = Create();
        await using PgSession session = await source.OpenSessionAsync();
        await session.ExecuteAsync("CREATE TABLE tx_sql_error (n int PRIMARY KEY)");
        await Assert.ThrowsAsync<PgException>(() => session.InTransactionAsync(async () =>
        {
            await session.ExecuteAsync("INSERT INTO tx_sql_error VALUES (1)");
            await session.ExecuteAsync("INSERT INTO tx_sql_error VALUES (1)");
        }));
        Assert.Equal(0L, await CountAsync(session, "tx_sql_error"));
    }

    [Fact]
    public async Task InTransaction_Nested_IsRejectedWithoutDisturbingTheOuterTransaction()
    {
        await using PgDataSource source = Create();
        await using PgSession session = await source.OpenSessionAsync();
        await session.ExecuteAsync("CREATE TABLE tx_nested (n int)");
        await session.InTransactionAsync(async () =>
        {
            await session.ExecuteAsync("INSERT INTO tx_nested VALUES (1)");
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.InTransactionAsync(() => Task.CompletedTask));
        });
        Assert.Equal(1L, await CountAsync(session, "tx_nested"));
    }

    [Fact]
    public async Task InTransaction_NullWork_Throws()
    {
        await using PgDataSource source = Create();
        await using PgSession session = await source.OpenSessionAsync();
        await Assert.ThrowsAsync<ArgumentNullException>(() => session.InTransactionAsync((Func<Task>)null!));
    }

    [Fact]
    public async Task InTransaction_DeferredConstraintFailingAtCommit_RollsBackAndThrows()
    {
        await using PgDataSource source = Create();
        await using PgSession session = await source.OpenSessionAsync();
        await session.ExecuteAsync("CREATE TABLE tx_deferred (n int CONSTRAINT ck_deferred UNIQUE DEFERRABLE INITIALLY DEFERRED)");
        PgException error = await Assert.ThrowsAsync<PgException>(() => session.InTransactionAsync(async () =>
        {
            await session.ExecuteAsync("INSERT INTO tx_deferred VALUES (1), (1)");
        }));
        Assert.True(error.IsUniqueViolation);
        Assert.Equal(PgTransactionStatus.Idle, session.TransactionStatus);
        Assert.Equal(0L, await CountAsync(session, "tx_deferred"));
    }

    [Fact]
    public async Task InTransaction_ConcurrentSessions_SeeOnlyCommittedData()
    {
        await using PgDataSource source = Create();
        await using PgSession writer = await source.OpenSessionAsync();
        await using PgSession reader = await source.OpenSessionAsync();
        await writer.ExecuteAsync("CREATE TABLE tx_isolation (n int)");
        await writer.InTransactionAsync(async () =>
        {
            await writer.ExecuteAsync("INSERT INTO tx_isolation VALUES (1)");
            Assert.Equal(0L, await CountAsync(reader, "tx_isolation"));
        });
        Assert.Equal(1L, await CountAsync(reader, "tx_isolation"));
    }

    [Fact]
    public async Task InTransaction_SerializableConflicts_SurfaceAsSerializationFailure()
    {
        await using PgDataSource source = Create();
        await using PgSession setup = await source.OpenSessionAsync();
        await setup.ExecuteAsync("CREATE TABLE tx_serial (n int)");
        await setup.ExecuteAsync("INSERT INTO tx_serial VALUES (0)");
        await using PgSession first = await source.OpenSessionAsync();
        await using PgSession second = await source.OpenSessionAsync();
        await first.ExecuteAsync("BEGIN ISOLATION LEVEL REPEATABLE READ");
        await second.ExecuteAsync("BEGIN ISOLATION LEVEL REPEATABLE READ");
        await first.QueryAsync("SELECT n FROM tx_serial");
        await second.QueryAsync("SELECT n FROM tx_serial");
        await first.ExecuteAsync("UPDATE tx_serial SET n = 1");
        Task<int> blocked = second.ExecuteAsync("UPDATE tx_serial SET n = 2");
        await Task.Delay(200);
        await first.ExecuteAsync("COMMIT");
        PgException error = await Assert.ThrowsAsync<PgException>(() => blocked);
        Assert.Equal(PgSqlStates.SerializationFailure, error.SqlState);
        await second.ExecuteAsync("ROLLBACK");
    }
}

public sealed class PgSessionDisposeTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private PgDataSource Create() => new(database.Settings);

    [Fact]
    public async Task Dispose_ThenQuery_ThrowsObjectDisposed()
    {
        await using PgDataSource source = Create();
        PgSession session = await source.OpenSessionAsync();
        await session.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.QueryAsync("SELECT 1"));
    }

    [Fact]
    public async Task Dispose_Twice_ReturnsTheConnectionOnlyOnce()
    {
        await using PgDataSource source = Create();
        PgSession session = await source.OpenSessionAsync();
        await session.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal(1, source.IdleCount);
    }

    [Fact]
    public async Task Dispose_ThenExecute_ThrowsObjectDisposed()
    {
        await using PgDataSource source = Create();
        PgSession session = await source.OpenSessionAsync();
        await session.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ExecuteAsync("SELECT 1"));
    }

    [Fact]
    public async Task Dispose_ThenRunScript_ThrowsObjectDisposed()
    {
        await using PgDataSource source = Create();
        PgSession session = await source.OpenSessionAsync();
        await session.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.RunScriptAsync("SELECT 1"));
    }

    [Fact]
    public async Task Dispose_ThenTransactionStatus_ThrowsObjectDisposed()
    {
        await using PgDataSource source = Create();
        PgSession session = await source.OpenSessionAsync();
        await session.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => _ = session.TransactionStatus);
    }
}
