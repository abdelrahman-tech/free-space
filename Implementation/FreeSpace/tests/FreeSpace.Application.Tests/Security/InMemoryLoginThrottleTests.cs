using FreeSpace.Application.Security;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Security;

public sealed class InMemoryLoginThrottleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly ManualTimeProvider _clock = new(Now);

    private InMemoryLoginThrottle Create(int maximumFailures = 3, int windowMinutes = 10, int lockMinutes = 15, int maximumNames = 10_000)
        => new(_clock, new LoginThrottleOptions(maximumFailures, TimeSpan.FromMinutes(windowMinutes), TimeSpan.FromMinutes(lockMinutes), maximumNames));

    private static void Fail(InMemoryLoginThrottle throttle, string name, int times) { for (int attempt = 0; attempt < times; attempt++) throttle.RecordFailure(name); }

    [Fact] public void Constructor_DefaultOptions_AreFiveFailuresFifteenMinutes() { InMemoryLoginThrottle throttle = new(_clock); Fail(throttle, "x", 5); Assert.Equal(TimeSpan.FromMinutes(15), throttle.GetRemainingLock("x")); }
    [Fact] public void Constructor_ZeroMaximumFailures_Throws() => Assert.Throws<DomainValidationException>(() => Create(maximumFailures: 0));
    [Fact] public void Constructor_NonPositiveWindow_Throws() => Assert.Throws<DomainValidationException>(() => Create(windowMinutes: 0));
    [Fact] public void Constructor_NonPositiveLockDuration_Throws() => Assert.Throws<DomainValidationException>(() => Create(lockMinutes: 0));
    [Fact] public void Constructor_ZeroTrackedNames_Throws() => Assert.Throws<DomainValidationException>(() => Create(maximumNames: 0));

    [Fact] public void RecordFailure_BelowTheThreshold_DoesNotLock() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 2); Assert.Null(throttle.GetRemainingLock("ali")); }
    [Fact] public void RecordFailure_AtTheThreshold_Locks() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 3); Assert.Equal(TimeSpan.FromMinutes(15), throttle.GetRemainingLock("ali")); }
    [Fact]
    public void RecordFailure_FailuresOutsideTheWindow_DoNotAccumulate()
    {
        InMemoryLoginThrottle throttle = Create();
        Fail(throttle, "ali", 2);
        _clock.Advance(TimeSpan.FromMinutes(11));
        Fail(throttle, "ali", 2);
        Assert.Null(throttle.GetRemainingLock("ali"));
    }
    [Fact]
    public void RecordFailure_HammeringWhileLocked_DoesNotExtendTheLock()
    {
        InMemoryLoginThrottle throttle = Create();
        Fail(throttle, "ali", 3);
        _clock.Advance(TimeSpan.FromMinutes(10));
        Fail(throttle, "ali", 20);
        Assert.Equal(TimeSpan.FromMinutes(5), throttle.GetRemainingLock("ali"));
    }
    [Fact]
    public void RecordFailure_AfterTheLockExpires_StartsAFreshCount()
    {
        InMemoryLoginThrottle throttle = Create();
        Fail(throttle, "ali", 3);
        _clock.Advance(TimeSpan.FromMinutes(16));
        Fail(throttle, "ali", 2);
        Assert.Null(throttle.GetRemainingLock("ali"));
        Fail(throttle, "ali", 1);
        Assert.NotNull(throttle.GetRemainingLock("ali"));
    }
    [Fact] public void RecordFailure_NamesAreCaseAndWhitespaceInsensitive() { InMemoryLoginThrottle throttle = Create(); throttle.RecordFailure("Ali"); throttle.RecordFailure(" ali "); throttle.RecordFailure("ALI"); Assert.NotNull(throttle.GetRemainingLock("ali")); }
    [Fact] public void RecordFailure_DifferentNamesAreIndependent() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 3); Assert.Null(throttle.GetRemainingLock("omar")); }
    [Fact] public void RecordFailure_WhenFullOfLiveEntries_IgnoresNewNamesWithoutThrowing() { InMemoryLoginThrottle throttle = Create(maximumNames: 2); throttle.RecordFailure("a"); throttle.RecordFailure("b"); throttle.RecordFailure("c"); Assert.Equal(2, throttle.TrackedNameCount); }
    [Fact]
    public void RecordFailure_WhenFull_EvictsStaleEntriesToMakeRoom()
    {
        InMemoryLoginThrottle throttle = Create(maximumNames: 2);
        throttle.RecordFailure("a");
        throttle.RecordFailure("b");
        _clock.Advance(TimeSpan.FromMinutes(11));
        throttle.RecordFailure("c");
        Assert.Equal(1, throttle.TrackedNameCount);
    }

    [Fact] public void GetRemainingLock_UnknownName_IsNull() => Assert.Null(Create().GetRemainingLock("nobody"));
    [Fact] public void GetRemainingLock_ShrinksAsTimePasses() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 3); _clock.Advance(TimeSpan.FromMinutes(5)); Assert.Equal(TimeSpan.FromMinutes(10), throttle.GetRemainingLock("ali")); }
    [Fact] public void GetRemainingLock_AtTheExactUnlockInstant_IsNull() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 3); _clock.Advance(TimeSpan.FromMinutes(15)); Assert.Null(throttle.GetRemainingLock("ali")); }
    [Fact] public void GetRemainingLock_NullName_DoesNotThrow() => Assert.Null(Create().GetRemainingLock(null!));
    [Fact] public void GetRemainingLock_OneTickBeforeUnlock_IsStillLocked() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 3); _clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromTicks(1)); Assert.Equal(TimeSpan.FromTicks(1), throttle.GetRemainingLock("ali")); }

    [Fact] public void RecordSuccess_ResetsTheFailureCount() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 2); throttle.RecordSuccess("ali"); Fail(throttle, "ali", 2); Assert.Null(throttle.GetRemainingLock("ali")); }
    [Fact] public void RecordSuccess_DoesNotUnlockACoolingDownAccount() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 3); throttle.RecordSuccess("ali"); Assert.NotNull(throttle.GetRemainingLock("ali")); }
    [Fact] public void RecordSuccess_UnknownName_IsHarmless() { InMemoryLoginThrottle throttle = Create(); throttle.RecordSuccess("ghost"); Assert.Equal(0, throttle.TrackedNameCount); }
    [Fact] public void RecordSuccess_ForgetsTheName() { InMemoryLoginThrottle throttle = Create(); throttle.RecordFailure("ali"); throttle.RecordSuccess("ali"); Assert.Equal(0, throttle.TrackedNameCount); }
    [Fact] public void RecordSuccess_AfterTheLockExpired_ClearsTheEntry() { InMemoryLoginThrottle throttle = Create(); Fail(throttle, "ali", 3); _clock.Advance(TimeSpan.FromMinutes(16)); throttle.RecordSuccess("ali"); Assert.Equal(0, throttle.TrackedNameCount); }
}
