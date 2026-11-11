using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Reports;

public sealed record ReportOptions(string TimeZoneId = "Africa/Cairo", int MaximumDays = 366);

/// <summary>UC-10: scheduled-versus-actual room usage per room and campus day.</summary>
public sealed class ReportService
{
    public static readonly DateOnly EarliestDate = new(2000, 1, 1);
    public static readonly DateOnly LatestDate = new(2100, 12, 31);

    private readonly IScheduleSlotRepository _slots;
    private readonly IOccupancyRepository _occupancy;
    private readonly IUsageReportRepository _reports;
    private readonly TimeProvider _clock;
    private readonly ReportOptions _options;
    private readonly TimeZoneInfo _zone;

    public ReportService(IScheduleSlotRepository slots, IOccupancyRepository occupancy, IUsageReportRepository reports,
        TimeProvider clock, ReportOptions? options = null)
    {
        _slots = slots;
        _occupancy = occupancy;
        _reports = reports;
        _clock = clock;
        _options = options ?? new ReportOptions();
        Guard.InRange(_options.MaximumDays, 1, 3660, nameof(options.MaximumDays));
        try { _zone = TimeZoneInfo.FindSystemTimeZoneById(_options.TimeZoneId); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new DomainValidationException(nameof(options), $"Unknown time zone '{_options.TimeZoneId}'.");
        }
    }

    /// <summary>
    /// Builds and stores the report. Scheduled minutes come from the timetable; actual minutes from closed sessions, split at
    /// campus-local midnight (each session/day piece is rounded half away from zero, as <c>OccupancySession.ActualMinutes</c> does).
    /// Active sessions are not counted until they end.
    /// </summary>
    public async Task<UsageReport> GenerateUsageReportAsync(Actor actor, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ViewReports);
        if (to < from)
            throw new DomainValidationException(nameof(to), "The end date cannot be before the start date.");
        if (from < EarliestDate || to > LatestDate)
            throw new DomainValidationException(nameof(from), $"Dates must be between {EarliestDate:yyyy-MM-dd} and {LatestDate:yyyy-MM-dd}.");
        int dayCount = to.DayNumber - from.DayNumber + 1;
        if (dayCount > _options.MaximumDays)
            throw new DomainValidationException(nameof(to), $"A report can cover at most {_options.MaximumDays} days.");

        Dictionary<(Guid RoomId, DateOnly Date), int> scheduled = [];
        foreach (ScheduleSlot slot in await _slots.ListAsync(null, cancellationToken))
        {
            for (int offset = 0; offset < dayCount; offset++)
            {
                DateOnly date = from.AddDays(offset);
                if (slot.OccursOn(date))
                    scheduled[(slot.RoomId, date)] = scheduled.GetValueOrDefault((slot.RoomId, date)) + slot.DurationMinutes();
            }
        }

        Dictionary<(Guid RoomId, DateOnly Date), int> actual = [];
        DateTimeOffset windowStart = LocalDayStartUtc(from);
        DateTimeOffset windowEnd = LocalDayStartUtc(to.AddDays(1));
        foreach (OccupancySession session in await _occupancy.ListClosedOverlappingAsync(windowStart, windowEnd, cancellationToken))
            AddActualMinutes(session, from, to, actual);

        List<UsageReportEntry> entries = scheduled.Keys.Union(actual.Keys)
            .OrderBy(key => key.Date).ThenBy(key => key.RoomId)
            .Select(key =>
            {
                int dayLength = MinutesInCampusDay(key.Date); // 1380, 1440 or 1500 around daylight-saving changes
                return new UsageReportEntry(key.RoomId, key.Date,
                    Math.Min(scheduled.GetValueOrDefault(key), dayLength),   // overlapping legacy slots cannot exceed the day
                    Math.Min(actual.GetValueOrDefault(key), dayLength));
            })
            .ToList();

        UsageReport report = new(Guid.CreateVersion7(), from, to, _clock.GetUtcNow(), entries);
        await _reports.AddAsync(report, cancellationToken);
        return report;
    }

    public async Task<UsageReport> GetUsageReportAsync(Actor actor, Guid reportId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ViewReports);
        return await _reports.FindByIdAsync(reportId, cancellationToken) ?? throw new NotFoundException("Report not found.");
    }

    public Task<IReadOnlyList<UsageReport>> ListUsageReportsAsync(Actor actor, int limit, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ViewReports);
        Guard.InRange(limit, 1, 100, nameof(limit));
        return _reports.ListRecentAsync(limit, cancellationToken);
    }

    private void AddActualMinutes(OccupancySession session, DateOnly from, DateOnly to, Dictionary<(Guid RoomId, DateOnly Date), int> actual)
    {
        if (session.CheckOutTime is not { } checkOut || checkOut <= session.CheckInTime) return;
        DateOnly firstDay = LocalDate(session.CheckInTime);
        DateOnly lastDay = LocalDate(checkOut.AddTicks(-1)); // a check-out exactly at midnight belongs to the previous day

        for (DateOnly day = firstDay; day <= lastDay; day = day.AddDays(1))
        {
            if (day >= from && day <= to)
            {
                DateTimeOffset pieceStart = session.CheckInTime > LocalDayStartUtc(day) ? session.CheckInTime : LocalDayStartUtc(day);
                DateTimeOffset dayEnd = LocalDayStartUtc(day.AddDays(1));
                DateTimeOffset pieceEnd = checkOut < dayEnd ? checkOut : dayEnd;
                int minutes = (int)Math.Round((pieceEnd - pieceStart).TotalMinutes, MidpointRounding.AwayFromZero);
                if (minutes > 0)
                    actual[(session.RoomId, day)] = actual.GetValueOrDefault((session.RoomId, day)) + minutes;
            }
            if (day == DateOnly.MaxValue) break;
        }
    }

    private int MinutesInCampusDay(DateOnly date) => (int)(LocalDayStartUtc(date.AddDays(1)) - LocalDayStartUtc(date)).TotalMinutes;

    private DateOnly LocalDate(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, _zone).DateTime);

    /// <summary>The instant a campus day begins; if midnight does not exist (spring-forward gap) the first valid moment of that day.</summary>
    private DateTimeOffset LocalDayStartUtc(DateOnly date)
    {
        DateTime local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (_zone.IsInvalidTime(local)) local = local.AddMinutes(15);
        return new DateTimeOffset(local, _zone.GetUtcOffset(local)).ToUniversalTime();
    }
}
