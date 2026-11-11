using FreeSpace.Application.Abstractions;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Usage;

namespace FreeSpace.Application.Occupancy;

public sealed record AutoCheckoutOptions(int IntervalSeconds = 30, int BatchSize = 100);

public sealed record AutoCheckoutFailure(Guid SessionId, string Error);

public sealed record AutoCheckoutResult(int Closed, int AlreadyClosed, IReadOnlyList<AutoCheckoutFailure> Failures);

/// <summary>
/// The system timer of UC-5. Expiry is driven by the persisted <c>expectedEndTime</c>, never by in-memory timers, so a restart
/// loses nothing (NFR-5). One failing session never prevents the others from being closed.
/// </summary>
public sealed class AutoCheckoutScheduler
{
    private const int MaximumBatchesPerTick = 100;

    private readonly IOccupancyRepository _occupancy;
    private readonly OccupancyService _occupancyService;
    private readonly TimeProvider _clock;
    private readonly AutoCheckoutOptions _options;

    public AutoCheckoutScheduler(IOccupancyRepository occupancy, OccupancyService occupancyService, TimeProvider clock, AutoCheckoutOptions? options = null)
    {
        _occupancy = occupancy;
        _occupancyService = occupancyService;
        _clock = clock;
        _options = options ?? new AutoCheckoutOptions();
        Guard.InRange(_options.IntervalSeconds, 1, 3600, nameof(options.IntervalSeconds));
        Guard.InRange(_options.BatchSize, 1, 1000, nameof(options.BatchSize));
    }

    /// <summary>Seconds between ticks; the hosting layer runs <see cref="TickAsync"/> on this period.</summary>
    public int IntervalSeconds => _options.IntervalSeconds;

    public async Task<IReadOnlyList<OccupancySession>> FindExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
        => await _occupancy.FindExpiredActiveAsync(now, _options.BatchSize, cancellationToken);

    /// <summary>Closes every session that is past its expected end. Safe to run concurrently or repeatedly.</summary>
    public async Task<AutoCheckoutResult> TickAsync(CancellationToken cancellationToken)
    {
        int closed = 0;
        int alreadyClosed = 0;
        List<AutoCheckoutFailure> failures = [];
        DateTimeOffset now = _clock.GetUtcNow();

        for (int batchNumber = 0; batchNumber < MaximumBatchesPerTick; batchNumber++)
        {
            IReadOnlyList<OccupancySession> batch = await FindExpiredAsync(now, cancellationToken);
            int progressInBatch = 0;
            foreach (OccupancySession session in batch)
            {
                try
                {
                    if (await _occupancyService.AutoCheckoutAsync(session, cancellationToken)) closed++; else alreadyClosed++;
                    progressInBatch++;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    failures.Add(new AutoCheckoutFailure(session.Id, error.Message));
                }
            }
            if (batch.Count < _options.BatchSize || progressInBatch == 0) break; // drained, or only failing sessions remain
        }
        return new AutoCheckoutResult(closed, alreadyClosed, failures);
    }
}
