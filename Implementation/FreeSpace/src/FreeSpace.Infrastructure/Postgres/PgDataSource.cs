using System.Collections.Concurrent;

namespace FreeSpace.Infrastructure.Postgres;

/// <summary>
/// A bounded pool of <see cref="PgConnection"/>s. At most <see cref="PgConnectionSettings.MaximumPoolSize"/> connections
/// exist at once; callers beyond that wait up to the connection timeout. Broken, expired or mid-transaction connections are
/// closed instead of being reused.
/// </summary>
public sealed class PgDataSource : IAsyncDisposable
{
    private readonly SemaphoreSlim _slots;
    private readonly ConcurrentStack<PgConnection> _idle = new();
    private int _disposed;

    public PgDataSource(PgConnectionSettings settings)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        if (settings.MaximumPoolSize < 1) throw new ArgumentOutOfRangeException(nameof(settings), "The pool must hold at least one connection.");
        _slots = new SemaphoreSlim(settings.MaximumPoolSize, settings.MaximumPoolSize);
    }

    public PgConnectionSettings Settings { get; }

    /// <summary>Number of connections currently parked in the pool (for diagnostics and tests).</summary>
    public int IdleCount => _idle.Count;

    public static PgDataSource FromConnectionString(string connectionString) => new(PgConnectionSettings.Parse(connectionString));

    /// <summary>Leases a connection. Dispose the returned session to give it back.</summary>
    public async Task<PgSession> OpenSessionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (!await _slots.WaitAsync(Settings.ConnectionTimeout, cancellationToken).ConfigureAwait(false))
            throw new TimeoutException($"No pooled connection became available within {Settings.ConnectionTimeout.TotalSeconds:0.#} s (pool size {Settings.MaximumPoolSize}).");
        try
        {
            PgConnection connection = await TakeOrCreateAsync(cancellationToken).ConfigureAwait(false);
            return new PgSession(this, connection);
        }
        catch
        {
            _slots.Release();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        while (_idle.TryPop(out PgConnection? connection)) await connection.DisposeAsync().ConfigureAwait(false);
    }

    internal async ValueTask ReturnAsync(PgConnection connection)
    {
        try
        {
            if (Volatile.Read(ref _disposed) == 1 || !await TryResetAsync(connection).ConfigureAwait(false))
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                return;
            }
            _idle.Push(connection);
            if (Volatile.Read(ref _disposed) == 1 && _idle.TryPop(out PgConnection? leftover)) await leftover.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<PgConnection> TakeOrCreateAsync(CancellationToken cancellationToken)
    {
        while (_idle.TryPop(out PgConnection? candidate))
        {
            bool expired = DateTimeOffset.UtcNow - candidate.LastUsedAt > Settings.ConnectionIdleLifetime;
            if (!candidate.IsBroken && !expired) return candidate;
            await candidate.DisposeAsync().ConfigureAwait(false);
        }
        return await PgConnection.OpenAsync(Settings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A leased connection may still be inside a transaction (the caller forgot or failed); roll it back or drop it.</summary>
    private static async Task<bool> TryResetAsync(PgConnection connection)
    {
        if (connection.IsBroken) return false;
        if (connection.TransactionStatus == PgTransactionStatus.Idle) return true;
        try
        {
            await connection.ExecuteAsync("ROLLBACK").ConfigureAwait(false);
            return connection.TransactionStatus == PgTransactionStatus.Idle;
        }
        catch (Exception error) when (error is PgException or PgProtocolException or IOException or TimeoutException or InvalidOperationException)
        {
            return false;
        }
    }
}

/// <summary>A pooled connection on loan. Disposing it returns the connection to the pool (rolling back an open transaction).</summary>
public sealed class PgSession : IAsyncDisposable
{
    private readonly PgDataSource _owner;
    private PgConnection? _connection;

    internal PgSession(PgDataSource owner, PgConnection connection)
    {
        _owner = owner;
        _connection = connection;
    }

    public PgTransactionStatus TransactionStatus => Connection.TransactionStatus;

    public Task<PgResultSet> QueryAsync(string sql, IReadOnlyList<object?>? parameters = null, CancellationToken cancellationToken = default)
        => Connection.QueryAsync(sql, parameters, cancellationToken);

    public Task<int> ExecuteAsync(string sql, IReadOnlyList<object?>? parameters = null, CancellationToken cancellationToken = default)
        => Connection.ExecuteAsync(sql, parameters, cancellationToken);

    public Task<PgScriptResult> RunScriptAsync(string sql, CancellationToken cancellationToken = default)
        => Connection.RunScriptAsync(sql, cancellationToken);

    /// <summary>Runs <paramref name="work"/> inside BEGIN … COMMIT; any exception rolls back and is rethrown.</summary>
    public async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Connection.TransactionStatus != PgTransactionStatus.Idle)
            throw new InvalidOperationException("A transaction is already open on this session; nested transactions are not supported.");
        await Connection.ExecuteAsync("BEGIN", null, cancellationToken).ConfigureAwait(false);
        T result;
        try
        {
            result = await work().ConfigureAwait(false);
        }
        catch
        {
            await TryRollbackAsync().ConfigureAwait(false);
            throw;
        }
        try
        {
            await Connection.ExecuteAsync("COMMIT", null, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await TryRollbackAsync().ConfigureAwait(false);
            throw;
        }
        return result;
    }

    public async Task InTransactionAsync(Func<Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        await InTransactionAsync(async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        PgConnection? connection = Interlocked.Exchange(ref _connection, null);
        if (connection is not null) await _owner.ReturnAsync(connection).ConfigureAwait(false);
    }

    private PgConnection Connection => _connection ?? throw new ObjectDisposedException(nameof(PgSession));

    private async Task TryRollbackAsync()
    {
        if (_connection is null || _connection.IsBroken || _connection.TransactionStatus == PgTransactionStatus.Idle) return;
        try { await _connection.ExecuteAsync("ROLLBACK").ConfigureAwait(false); }
        catch (Exception error) when (error is PgException or PgProtocolException or IOException or TimeoutException) { }
    }
}
