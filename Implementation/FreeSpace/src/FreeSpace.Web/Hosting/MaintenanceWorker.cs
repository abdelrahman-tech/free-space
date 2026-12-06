using FreeSpace.Application.Devices;
using FreeSpace.Application.Occupancy;

namespace FreeSpace.Web.Hosting;

/// <summary>
/// The "system timer" of UC-5. Runs one tick at start-up (closing everything that expired while the server was down, NFR-5),
/// then every interval; also purges stale scan challenges hourly. Failures are logged and never stop the loop.
/// </summary>
public sealed class MaintenanceWorker(AutoCheckoutScheduler scheduler, DeviceService devices, TimeProvider clock, ILogger<MaintenanceWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(1);

    private DateTimeOffset _nextPurge = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(scheduler.IntervalSeconds), clock);
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One maintenance pass. Public so tests (and operators) can trigger it without waiting for the timer.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            AutoCheckoutResult result = await scheduler.TickAsync(cancellationToken);
            if (result.Closed > 0)
                logger.LogInformation("Auto-checkout closed {Closed} session(s).", result.Closed);
            foreach (AutoCheckoutFailure failure in result.Failures)
                logger.LogWarning("Auto-checkout of session {SessionId} failed: {Error}", failure.SessionId, failure.Error);

            DateTimeOffset now = clock.GetUtcNow();
            if (now >= _nextPurge)
            {
                int purged = await devices.PurgeExpiredChallengesAsync(cancellationToken);
                _nextPurge = now + PurgeInterval;
                if (purged > 0) logger.LogDebug("Purged {Purged} expired scan challenge(s).", purged);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogError(error, "Maintenance pass failed; it will be retried on the next tick.");
        }
    }
}
