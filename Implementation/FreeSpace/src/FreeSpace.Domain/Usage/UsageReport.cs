using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Usage;

/// <summary>A scheduled-vs-actual room usage report for a date range; owns its entries (composition).</summary>
public sealed class UsageReport
{
    private readonly List<UsageReportEntry> _entries;

    public UsageReport(Guid id, DateOnly periodStart, DateOnly periodEnd, DateTimeOffset generatedAt, IEnumerable<UsageReportEntry> entries)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        if (periodEnd < periodStart)
            throw new DomainValidationException(nameof(periodEnd), "periodEnd cannot be before periodStart.");
        ArgumentNullException.ThrowIfNull(entries);

        List<UsageReportEntry> validated = [];
        HashSet<(Guid RoomId, DateOnly Date)> seen = [];
        foreach (UsageReportEntry entry in entries)
        {
            Guard.NotNull(entry, nameof(entries));
            if (entry.Date < periodStart || entry.Date > periodEnd)
                throw new DomainValidationException(nameof(entries), $"Entry date {entry.Date:yyyy-MM-dd} is outside the report period.");
            if (!seen.Add((entry.RoomId, entry.Date)))
                throw new DomainValidationException(nameof(entries), $"Duplicate entry for room {entry.RoomId} on {entry.Date:yyyy-MM-dd}.");
            validated.Add(entry);
        }

        PeriodStart = periodStart;
        PeriodEnd = periodEnd;
        GeneratedAt = generatedAt;
        _entries = validated;
    }

    public Guid Id { get; }

    public DateOnly PeriodStart { get; }

    public DateOnly PeriodEnd { get; }

    public DateTimeOffset GeneratedAt { get; }

    public IReadOnlyList<UsageReportEntry> Entries => _entries.AsReadOnly();

    public int TotalScheduledMinutes() => _entries.Sum(entry => entry.ScheduledMinutes);

    public int TotalActualMinutes() => _entries.Sum(entry => entry.ActualMinutes);

    /// <summary>Actual ÷ scheduled minutes (may exceed 1 for unscheduled use); 0 when nothing was scheduled.</summary>
    public double UtilizationRate()
    {
        int scheduled = TotalScheduledMinutes();
        return scheduled == 0 ? 0.0 : (double)TotalActualMinutes() / scheduled;
    }
}
