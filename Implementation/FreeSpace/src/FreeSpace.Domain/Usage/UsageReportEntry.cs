using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Usage;

/// <summary>Scheduled vs. actual minutes for one room on one day (a row of a <see cref="UsageReport"/>).</summary>
public sealed class UsageReportEntry
{
    /// <summary>The longest civil day: 25 hours when clocks fall back (Egypt repeats 23:00-24:00 in October).</summary>
    public const int MaximumMinutesPerDay = 25 * 60;

    public UsageReportEntry(Guid roomId, DateOnly date, int scheduledMinutes, int actualMinutes)
    {
        RoomId = Guard.NotEmpty(roomId, nameof(roomId));
        Date = date;
        ScheduledMinutes = Guard.InRange(scheduledMinutes, 0, MaximumMinutesPerDay, nameof(scheduledMinutes));
        ActualMinutes = Guard.InRange(actualMinutes, 0, MaximumMinutesPerDay, nameof(actualMinutes));
    }

    public Guid RoomId { get; }

    public DateOnly Date { get; }

    public int ScheduledMinutes { get; }

    public int ActualMinutes { get; }

    /// <summary>Actual minus scheduled: negative means the room was used less than scheduled.</summary>
    public int VarianceMinutes() => ActualMinutes - ScheduledMinutes;
}
