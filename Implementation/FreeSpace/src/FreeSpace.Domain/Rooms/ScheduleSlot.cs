using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Rooms;

/// <summary>A weekly recurring timetable slot of a room within an effective date range (aggregation: reassignable to another room).</summary>
public sealed class ScheduleSlot
{
    public const int MaximumCourseCodeLength = 32;

    public ScheduleSlot(
        Guid id, Guid roomId, DayOfWeek dayOfWeek, TimeOnly startTime, TimeOnly endTime,
        string? courseCode, DateOnly effectiveFrom, DateOnly effectiveTo)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        RoomId = Guard.NotEmpty(roomId, nameof(roomId));
        if (!Enum.IsDefined(dayOfWeek))
            throw new DomainValidationException(nameof(dayOfWeek), "dayOfWeek is not a valid day.");
        if (startTime.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new DomainValidationException(nameof(startTime), "startTime must be a whole minute.");
        if (endTime.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new DomainValidationException(nameof(endTime), "endTime must be a whole minute.");
        if (endTime <= startTime)
            throw new DomainValidationException(nameof(endTime), "endTime must be after startTime.");
        if (effectiveTo < effectiveFrom)
            throw new DomainValidationException(nameof(effectiveTo), "effectiveTo cannot be before effectiveFrom.");

        DayOfWeek = dayOfWeek;
        StartTime = startTime;
        EndTime = endTime;
        CourseCode = Guard.OptionalText(courseCode, nameof(courseCode), MaximumCourseCodeLength);
        EffectiveFrom = effectiveFrom;
        EffectiveTo = effectiveTo;
    }

    public Guid Id { get; }

    public Guid RoomId { get; }

    public DayOfWeek DayOfWeek { get; }

    /// <summary>ISO-8601 weekday number used by the database: Monday = 1 … Sunday = 7.</summary>
    public int IsoDayOfWeek => DayOfWeek == DayOfWeek.Sunday ? 7 : (int)DayOfWeek;

    public TimeOnly StartTime { get; }

    public TimeOnly EndTime { get; }

    public string? CourseCode { get; }

    public DateOnly EffectiveFrom { get; }

    public DateOnly EffectiveTo { get; }

    /// <summary>Length of the slot in minutes; exact because both times are whole minutes.</summary>
    public int DurationMinutes() => (int)(EndTime - StartTime).TotalMinutes;

    /// <summary>True when <paramref name="date"/> falls on this slot's weekday inside the inclusive effective range.</summary>
    public bool OccursOn(DateOnly date) => date.DayOfWeek == DayOfWeek && date >= EffectiveFrom && date <= EffectiveTo;
}
