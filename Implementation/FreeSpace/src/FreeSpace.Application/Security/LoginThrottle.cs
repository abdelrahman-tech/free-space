using System.Collections.Concurrent;
using FreeSpace.Domain.Common;

namespace FreeSpace.Application.Security;

public sealed record LoginThrottleOptions(int MaximumFailures = 5, TimeSpan? FailureWindow = null, TimeSpan? LockDuration = null, int MaximumTrackedNames = 10_000)
{
    public TimeSpan EffectiveFailureWindow => FailureWindow ?? TimeSpan.FromMinutes(15);

    public TimeSpan EffectiveLockDuration => LockDuration ?? TimeSpan.FromMinutes(15);
}

public interface ILoginThrottle
{
    /// <summary>The remaining lock time when the name is locked out, otherwise null.</summary>
    TimeSpan? GetRemainingLock(string username);

    void RecordFailure(string username);

    void RecordSuccess(string username);
}

/// <summary>
/// Locks a username for a while after repeated failures. Unknown usernames are tracked identically, so the lockout
/// behaviour reveals nothing about which accounts exist. Memory is bounded by <see cref="LoginThrottleOptions.MaximumTrackedNames"/>.
/// </summary>
public sealed class InMemoryLoginThrottle : ILoginThrottle
{
    private readonly TimeProvider _clock;
    private readonly LoginThrottleOptions _options;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public InMemoryLoginThrottle(TimeProvider clock, LoginThrottleOptions? options = null)
    {
        _clock = clock;
        _options = options ?? new LoginThrottleOptions();
        if (_options.MaximumFailures < 1)
            throw new DomainValidationException(nameof(options), "MaximumFailures must be at least 1.");
        if (_options.EffectiveFailureWindow <= TimeSpan.Zero || _options.EffectiveLockDuration <= TimeSpan.Zero)
            throw new DomainValidationException(nameof(options), "Window and lock duration must be positive.");
        if (_options.MaximumTrackedNames < 1)
            throw new DomainValidationException(nameof(options), "MaximumTrackedNames must be at least 1.");
    }

    public int TrackedNameCount => _entries.Count;

    public TimeSpan? GetRemainingLock(string username)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(Normalize(username), out Entry? entry) || entry.LockedUntil is not { } lockedUntil) return null;
            TimeSpan remaining = lockedUntil - _clock.GetUtcNow();
            return remaining > TimeSpan.Zero ? remaining : null;
        }
    }

    public void RecordFailure(string username)
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            string key = Normalize(username);
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                if (_entries.Count >= _options.MaximumTrackedNames) EvictStaleEntries(now);
                if (_entries.Count >= _options.MaximumTrackedNames) return; // saturated by live entries: cannot track more
                entry = new Entry();
                _entries[key] = entry;
            }

            if (entry.LockedUntil is { } lockedUntil && lockedUntil > now) return; // already locked: do not extend by hammering
            if (now - entry.WindowStart > _options.EffectiveFailureWindow || entry.LockedUntil is not null)
            {
                entry.WindowStart = now;
                entry.Failures = 0;
                entry.LockedUntil = null;
            }
            entry.Failures++;
            if (entry.Failures >= _options.MaximumFailures) entry.LockedUntil = now + _options.EffectiveLockDuration;
        }
    }

    public void RecordSuccess(string username)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(Normalize(username), out Entry? entry) && entry.LockedUntil is { } lockedUntil && lockedUntil > _clock.GetUtcNow())
                return; // a correct password must not unlock an account that is cooling down
            _entries.TryRemove(Normalize(username), out _);
        }
    }

    private void EvictStaleEntries(DateTimeOffset now)
    {
        foreach ((string key, Entry entry) in _entries)
        {
            bool lockExpired = entry.LockedUntil is { } lockedUntil && lockedUntil <= now;
            bool windowExpired = entry.LockedUntil is null && now - entry.WindowStart > _options.EffectiveFailureWindow;
            if (lockExpired || windowExpired) _entries.TryRemove(key, out _);
        }
    }

    private static string Normalize(string username) => (username ?? string.Empty).Trim().ToLowerInvariant();

    private sealed class Entry
    {
        public int Failures;
        public DateTimeOffset WindowStart;
        public DateTimeOffset? LockedUntil;
    }
}
