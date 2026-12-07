using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Usage;

/// <summary>
/// One instructor's use of one room from a specific device, from check-in until check-out.
/// It is both the live "occupied" marker and the historical usage record (FR-9).
/// </summary>
public sealed class OccupancySession
{
    public const int MinimumDurationMinutes = 1;
    public const int MaximumDurationMinutes = 480;

    public OccupancySession(
        Guid id,
        Guid roomId,
        Guid instructorId,
        Guid deviceId,
        DateTimeOffset checkInTime,
        DateTimeOffset expectedEndTime,
        DateTimeOffset? checkOutTime,
        CheckOutType? checkOutType)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        RoomId = Guard.NotEmpty(roomId, nameof(roomId));
        InstructorId = Guard.NotEmpty(instructorId, nameof(instructorId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        if (expectedEndTime <= checkInTime)
            throw new DomainValidationException(nameof(expectedEndTime), "expectedEndTime must be after checkInTime.");
        if (checkOutTime.HasValue != checkOutType.HasValue)
            throw new DomainValidationException(nameof(checkOutType), "checkOutTime and checkOutType must be set together.");
        if (checkOutTime < checkInTime)
            throw new DomainValidationException(nameof(checkOutTime), "checkOutTime cannot be before checkInTime.");
        if (checkOutType is { } type && !Enum.IsDefined(type))
            throw new DomainValidationException(nameof(checkOutType), "checkOutType is not a known value.");

        CheckInTime = checkInTime;
        ExpectedEndTime = expectedEndTime;
        CheckOutTime = checkOutTime;
        CheckOutType = checkOutType;
    }

    public Guid Id { get; }

    public Guid RoomId { get; }

    public Guid InstructorId { get; }

    public Guid DeviceId { get; }

    public DateTimeOffset CheckInTime { get; }

    public DateTimeOffset ExpectedEndTime { get; }

    public DateTimeOffset? CheckOutTime { get; private set; }

    public CheckOutType? CheckOutType { get; private set; }

    /// <summary>Opens a session that expires <paramref name="durationMinutes"/> after <paramref name="now"/> (default duration, UC-3 step 4).</summary>
    public static OccupancySession Start(Guid roomId, Guid instructorId, Guid deviceId, DateTimeOffset now, int durationMinutes)
    {
        Guard.InRange(durationMinutes, MinimumDurationMinutes, MaximumDurationMinutes, nameof(durationMinutes));
        return new OccupancySession(Guid.CreateVersion7(), roomId, instructorId, deviceId, now, now.AddMinutes(durationMinutes), null, null);
    }

    /// <summary>True while no check-out has been recorded.</summary>
    public bool IsActive() => CheckOutTime is null;

    /// <summary>True for an active session whose expected end has been reached (the end instant itself counts as expired).</summary>
    public bool IsExpired(DateTimeOffset now) => IsActive() && now >= ExpectedEndTime;

    /// <summary>Ends the session. Throws if already closed or if <paramref name="at"/> precedes the check-in.</summary>
    public void Close(CheckOutType type, DateTimeOffset at)
    {
        if (!Enum.IsDefined(type))
            throw new DomainValidationException(nameof(type), "type is not a known check-out type.");
        if (!IsActive())
            throw new InvalidStateException("The session is already closed.");
        if (at < CheckInTime)
            throw new DomainValidationException(nameof(at), "Check-out cannot be before check-in.");
        CheckOutTime = at;
        CheckOutType = type;
    }

    /// <summary>Used minutes, rounded half away from zero (matches the SQL report view). Only defined for closed sessions.</summary>
    public int ActualMinutes()
    {
        if (CheckOutTime is not { } checkOut)
            throw new InvalidStateException("An active session has no actual duration yet.");
        return (int)Math.Round((checkOut - CheckInTime).TotalMinutes, MidpointRounding.AwayFromZero);
    }
}
