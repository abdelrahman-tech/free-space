using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

/// <summary>What callers see when the database drops a connection under them (restart, failover, administrator termination).</summary>
public sealed class PgConnectionLostTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private static bool IsClientVocabulary(Exception error) => error is PgException or PgProtocolException;

    private async Task KillBackendAsync(int pid)
    {
        await using PgConnection killer = await PgConnection.OpenAsync(database.Settings);
        await killer.QueryAsync("SELECT pg_terminate_backend($1::int)", [pid]);
    }

    private static async Task<int> PidAsync(PgConnection connection) => (await connection.QueryAsync("SELECT pg_backend_pid() AS pid")).Rows[0].GetInt32("pid");

    private static async Task<Exception?> TryQueryAsync(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception error) { return error; }
    }

    [Fact]
    public async Task Lost_QueryAfterTheBackendWasTerminated_FailsInTheClientsOwnVocabulary()
    {
        await using PgConnection victim = await PgConnection.OpenAsync(database.Settings);
        await KillBackendAsync(await PidAsync(victim));
        Exception? error = await TryQueryAsync(() => victim.QueryAsync("SELECT 1"));
        Assert.NotNull(error);
        Assert.True(IsClientVocabulary(error!), $"Leaked {error!.GetType().FullName}: {error.Message}");
    }

    [Fact]
    public async Task Lost_AfterTheFailure_TheConnectionIsMarkedBroken()
    {
        await using PgConnection victim = await PgConnection.OpenAsync(database.Settings);
        await KillBackendAsync(await PidAsync(victim));
        await TryQueryAsync(() => victim.QueryAsync("SELECT 1"));
        Assert.True(victim.IsBroken);
    }

    [Fact]
    public async Task Lost_BrokenConnection_RefusesFurtherCommandsWithoutTouchingTheSocket()
    {
        await using PgConnection victim = await PgConnection.OpenAsync(database.Settings);
        await KillBackendAsync(await PidAsync(victim));
        await TryQueryAsync(() => victim.QueryAsync("SELECT 1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => victim.QueryAsync("SELECT 2"));
    }

    [Fact]
    public async Task Lost_ExecuteAfterTheBackendWasTerminated_FailsInTheClientsOwnVocabulary()
    {
        await using PgConnection victim = await PgConnection.OpenAsync(database.Settings);
        await KillBackendAsync(await PidAsync(victim));
        Exception? error = await TryQueryAsync(() => victim.ExecuteAsync("SELECT 1"));
        Assert.NotNull(error);
        Assert.True(IsClientVocabulary(error!), $"Leaked {error!.GetType().FullName}: {error.Message}");
    }

    [Fact]
    public async Task Lost_PooledSession_FailsOnceThenTheNextSessionGetsAFreshConnection()
    {
        await using PgDataSource source = new(database.Settings);
        int pid;
        await using (PgSession first = await source.OpenSessionAsync()) pid = (await first.QueryAsync("SELECT pg_backend_pid() AS pid")).Rows[0].GetInt32("pid");
        await KillBackendAsync(pid);
        Exception? error = await TryQueryAsync(async () =>
        {
            await using PgSession dead = await source.OpenSessionAsync();
            await dead.QueryAsync("SELECT 1");
        });
        await using PgSession recovered = await source.OpenSessionAsync();
        Assert.Equal(1, (await recovered.QueryAsync("SELECT 1 AS one")).Rows[0].GetInt32("one"));
        Assert.True(error is null || IsClientVocabulary(error), $"Leaked {error?.GetType().FullName}");
    }

    [Fact]
    public async Task Lost_RepeatedTerminations_NeverLeakATransportException()
    {
        await using PgDataSource source = new(database.Settings);
        for (int cycle = 0; cycle < 20; cycle++)
        {
            int pid;
            await using (PgSession warm = await source.OpenSessionAsync()) pid = (await warm.QueryAsync("SELECT pg_backend_pid() AS pid")).Rows[0].GetInt32("pid");
            await KillBackendAsync(pid);
            Exception? error = await TryQueryAsync(async () =>
            {
                await using PgSession session = await source.OpenSessionAsync();
                await session.QueryAsync("SELECT 1");
            });
            Assert.True(error is null || IsClientVocabulary(error), $"Cycle {cycle} leaked {error?.GetType().FullName}: {error?.Message}");
        }
    }
}
