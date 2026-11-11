using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Infrastructure.Time;

/// <summary>
/// Decorates a <see cref="TimeProvider"/> so every instant it reports is a whole number of microseconds,
/// the finest resolution PostgreSQL's <c>timestamptz</c> stores.
/// <para>
/// .NET clocks tick every 100 ns. Without this decorator a service that stamps an object with
/// <c>GetUtcNow()</c> returns <c>.1234567</c> in the response of the write, while the database (and every
/// later read) holds <c>.123456</c>; durations computed across a write and a later read then differ by
/// a fraction of a microsecond, and equality checks between a response and a re-read fail.
/// Truncating at the clock, rather than at each call site, keeps the invariant in one place.
/// Truncation (not rounding) never moves an instant forward, so "now" never lies in the future.
/// </para>
/// </summary>
public sealed class MicrosecondPrecisionTimeProvider(TimeProvider inner) : TimeProvider
{
    private readonly TimeProvider _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public override DateTimeOffset GetUtcNow() => PgParameterEncoder.TruncateToMicroseconds(_inner.GetUtcNow());

    public override TimeZoneInfo LocalTimeZone => _inner.LocalTimeZone;

    public override long TimestampFrequency => _inner.TimestampFrequency;

    public override long GetTimestamp() => _inner.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        => _inner.CreateTimer(callback, state, dueTime, period);
}
