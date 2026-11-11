namespace FreeSpace.Web.Tests.Support;

/// <summary>A clock the test moves by hand. Timers stay real, which is fine: tests drive the worker explicitly.</summary>
public sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Advance(TimeSpan amount) => Interlocked.Add(ref _ticks, amount.Ticks);
}
