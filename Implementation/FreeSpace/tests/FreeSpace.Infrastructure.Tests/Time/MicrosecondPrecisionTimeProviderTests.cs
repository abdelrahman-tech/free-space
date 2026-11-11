using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.Infrastructure.Time;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Time;

/// <summary>A clock that reports whatever instant it is told to, at full 100 ns resolution.</summary>
internal sealed class SettableTimeProvider(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public long Timestamp { get; set; }
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
    public int TimersCreated { get; private set; }

    public override DateTimeOffset GetUtcNow() => Now;
    public override TimeZoneInfo LocalTimeZone => Zone;
    public override long TimestampFrequency => 1_000_000_000;
    public override long GetTimestamp() => Timestamp;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        TimersCreated++;
        return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }
}

public sealed class MicrosecondPrecisionTimeProviderTests
{
    private static readonly DateTimeOffset WholeSecond = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static (SettableTimeProvider Inner, MicrosecondPrecisionTimeProvider Clock) Create(DateTimeOffset? start = null)
    {
        SettableTimeProvider inner = new(start ?? WholeSecond);
        return (inner, new MicrosecondPrecisionTimeProvider(inner));
    }

    [Fact]
    public void GetUtcNow_SevenDigitInstant_IsTruncatedToWholeMicroseconds()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        inner.Now = WholeSecond.AddTicks(1_234_567);
        Assert.Equal(WholeSecond.AddTicks(1_234_560), clock.GetUtcNow());
    }

    [Fact]
    public void GetUtcNow_AlreadyWholeMicrosecond_IsUnchanged()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        inner.Now = WholeSecond.AddTicks(1_234_560);
        Assert.Equal(inner.Now, clock.GetUtcNow());
    }

    [Fact]
    public void GetUtcNow_NinthTick_IsDroppedNotRoundedUp()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        inner.Now = WholeSecond.AddTicks(9);
        Assert.Equal(WholeSecond, clock.GetUtcNow());
    }

    [Fact]
    public void GetUtcNow_NeverReportsAnInstantAfterTheInnerClock()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        for (int extraTicks = 0; extraTicks < 100; extraTicks++)
        {
            inner.Now = WholeSecond.AddTicks(extraTicks);
            Assert.True(clock.GetUtcNow() <= inner.Now);
            Assert.True(inner.Now - clock.GetUtcNow() < TimeSpan.FromTicks(10));
        }
    }

    [Fact]
    public void GetUtcNow_InnerClockWithAnOffset_IsReportedInUtc()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        inner.Now = new DateTimeOffset(2026, 11, 5, 14, 0, 0, TimeSpan.FromHours(2)).AddTicks(7);
        DateTimeOffset reported = clock.GetUtcNow();
        Assert.Equal(TimeSpan.Zero, reported.Offset);
        Assert.Equal(WholeSecond, reported);
    }

    [Fact]
    public void GetUtcNow_TwoReadingsATwentyMinuteApart_DifferByExactlyTwentyMinutes()
    {
        // The defect this class fixes: a check-in stored at .123456 and a check-out computed at .1234567.
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create(WholeSecond.AddTicks(1_234_567));
        DateTimeOffset first = clock.GetUtcNow();
        inner.Now += TimeSpan.FromMinutes(20);
        Assert.Equal(TimeSpan.FromMinutes(20), clock.GetUtcNow() - first);
    }

    [Fact]
    public void GetUtcNow_LocalNow_IsTheTruncatedInstantInTheInnerTimeZone()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        inner.Zone = TimeZoneInfo.CreateCustomTimeZone("plus-two", TimeSpan.FromHours(2), "plus-two", "plus-two");
        inner.Now = WholeSecond.AddTicks(1_234_567);
        DateTimeOffset local = clock.GetLocalNow();
        Assert.Equal(TimeSpan.FromHours(2), local.Offset);
        Assert.Equal(WholeSecond.AddTicks(1_234_560), local.ToUniversalTime());
    }

    [Fact]
    public void Passthrough_NullInnerClock_Throws() => Assert.Throws<ArgumentNullException>(() => new MicrosecondPrecisionTimeProvider(null!));

    [Fact]
    public void Passthrough_LocalTimeZone_IsTheInnerClocksZone()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        inner.Zone = TimeZoneInfo.CreateCustomTimeZone("minus-five", TimeSpan.FromHours(-5), "minus-five", "minus-five");
        Assert.Same(inner.Zone, clock.LocalTimeZone);
    }

    [Fact]
    public void Passthrough_TimestampFrequencyAndValue_AreTheInnerClocks()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        inner.Timestamp = 123_456_789;
        Assert.Equal(1_000_000_000, clock.TimestampFrequency);
        Assert.Equal(123_456_789, clock.GetTimestamp());
    }

    [Fact]
    public void Passthrough_ElapsedTime_IsNotTruncated()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        long start = clock.GetTimestamp();
        inner.Timestamp = 1_500;                                     // 1.5 µs at 1 GHz: must not collapse to 1 µs
        Assert.Equal(TimeSpan.FromTicks(15), clock.GetElapsedTime(start));
    }

    [Fact]
    public void Passthrough_CreateTimer_IsDelegatedToTheInnerClock()
    {
        (SettableTimeProvider inner, MicrosecondPrecisionTimeProvider clock) = Create();
        using ITimer timer = clock.CreateTimer(_ => { }, null, TimeSpan.FromHours(1), Timeout.InfiniteTimeSpan);
        Assert.Equal(1, inner.TimersCreated);
    }

    [Fact]
    public void Passthrough_SystemClock_ReportsAWholeMicrosecondNow()
    {
        MicrosecondPrecisionTimeProvider clock = new(TimeProvider.System);
        for (int attempt = 0; attempt < 50; attempt++) Assert.Equal(0, clock.GetUtcNow().UtcTicks % 10);
    }
}

public sealed class MicrosecondPrecisionTimeProviderStorageTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private async Task<DateTimeOffset> RoundTripAsync(DateTimeOffset instant)
    {
        await using PgConnection connection = await PgConnection.OpenAsync(database.Settings);
        PgResultSet result = await connection.QueryAsync("SELECT $1::timestamptz AS value", [instant]);
        return result.Rows[0].GetDateTimeOffset("value");
    }

    [Fact]
    public async Task Stored_ClockReading_ComesBackExactlyAsReported()
    {
        SettableTimeProvider inner = new(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_567));
        DateTimeOffset reported = new MicrosecondPrecisionTimeProvider(inner).GetUtcNow();
        Assert.Equal(reported, await RoundTripAsync(reported));
    }

    [Fact]
    public async Task Stored_RawClockReading_WouldNotHaveSurvivedTheRoundTrip()
    {
        // Documents why the decorator exists: the undecorated instant is silently altered by storage.
        DateTimeOffset raw = new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);
        Assert.NotEqual(raw, await RoundTripAsync(raw));
    }

    [Fact]
    public async Task Stored_ManyReadingsWithEveryTickRemainder_AllRoundTripExactly()
    {
        SettableTimeProvider inner = new(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));
        MicrosecondPrecisionTimeProvider clock = new(inner);
        for (int remainder = 0; remainder < 10; remainder++)
        {
            inner.Now = new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero).AddTicks(987_650 + remainder);
            DateTimeOffset reported = clock.GetUtcNow();
            Assert.Equal(reported, await RoundTripAsync(reported));
        }
    }

    [Fact]
    public async Task Stored_ReadingPlusADuration_RoundTripsExactly()
    {
        SettableTimeProvider inner = new(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero).AddTicks(555_555_5));
        DateTimeOffset expectedEnd = new MicrosecondPrecisionTimeProvider(inner).GetUtcNow() + TimeSpan.FromMinutes(90);
        Assert.Equal(expectedEnd, await RoundTripAsync(expectedEnd));
    }

    [Fact]
    public async Task Stored_DstBoundaryInstant_RoundTripsExactly()
    {
        SettableTimeProvider inner = new(new DateTimeOffset(2026, 3, 29, 0, 59, 59, TimeSpan.Zero).AddTicks(9_999_999));
        DateTimeOffset reported = new MicrosecondPrecisionTimeProvider(inner).GetUtcNow();
        Assert.Equal(reported, await RoundTripAsync(reported));
    }
}
