using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Abstractions;

/// <summary>Persistence port for accounts. Instructors are returned without their devices or sessions loaded.</summary>
public interface IUserRepository
{
    Task<User?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Case-insensitive username lookup.</summary>
    Task<User?> FindByUsernameAsync(string username, CancellationToken cancellationToken);

    Task<IReadOnlyList<User>> ListAsync(UserType? type, CancellationToken cancellationToken);

    /// <summary>Inserts the account; throws <c>ConflictException</c> when the username is taken (case-insensitively).</summary>
    Task AddAsync(User user, CancellationToken cancellationToken);

    Task UpdateAsync(User user, CancellationToken cancellationToken);

    /// <summary>Active accounts that hold <paramref name="permissionCode"/>, not counting <paramref name="excludingUserId"/>.</summary>
    Task<int> CountActiveWithPermissionAsync(string permissionCode, Guid excludingUserId, CancellationToken cancellationToken);
}

public interface IPermissionRepository
{
    Task<IReadOnlyList<Permission>> ListAsync(CancellationToken cancellationToken);
}

public interface IDeviceRepository
{
    Task<Device?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<Device?> FindByFingerprintAsync(string keyFingerprint, CancellationToken cancellationToken);

    Task<IReadOnlyList<Device>> ListAsync(DeviceStatus? status, Guid? instructorId, CancellationToken cancellationToken);

    /// <summary>Inserts the device; throws <c>ConflictException</c> when the key fingerprint is already enrolled.</summary>
    Task AddAsync(Device device, CancellationToken cancellationToken);

    Task UpdateAsync(Device device, CancellationToken cancellationToken);
}

public interface IScanChallengeRepository
{
    Task AddAsync(ScanChallenge challenge, CancellationToken cancellationToken);

    Task<ScanChallenge?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Atomically marks the challenge used. True for exactly one caller; false when expired, missing or already used.</summary>
    Task<bool> TryConsumeAsync(Guid challengeId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Deletes challenges that expired before <paramref name="expiredBefore"/>; returns how many.</summary>
    Task<int> DeleteExpiredAsync(DateTimeOffset expiredBefore, CancellationToken cancellationToken);
}

public interface IRoomRepository
{
    /// <summary>Loads the room with its QR code and (when occupied) its current session.</summary>
    Task<Room?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<Room?> FindByCodeAsync(string code, CancellationToken cancellationToken);

    Task<Room?> FindByQrTokenAsync(string token, CancellationToken cancellationToken);

    Task<IReadOnlyList<Room>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Inserts the room (and its QR code); throws <c>ConflictException</c> on a duplicate code.</summary>
    Task AddAsync(Room room, CancellationToken cancellationToken);

    /// <summary>Persists details and QR code changes; throws <c>ConflictException</c> on a duplicate code.</summary>
    Task UpdateAsync(Room room, CancellationToken cancellationToken);

    /// <summary>Deletes the room and its QR code and timetable. Throws <c>ConflictException</c> when usage history references it.</summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>Atomic occupancy operations: the database, not the application, arbitrates races for a room.</summary>
public interface IOccupancyRepository
{
    /// <summary>
    /// Inserts an active session and marks the room occupied in one step.
    /// Throws <see cref="FreeSpace.Domain.Common.RoomNotAvailableException"/> if the room is taken and
    /// <c>ConflictException</c> if the instructor already has an active session.
    /// </summary>
    Task OpenAsync(OccupancySession session, CancellationToken cancellationToken);

    /// <summary>
    /// Persists the check-out and frees the room, but only if the stored session is still open.
    /// Returns false when somebody else (manual check-out or the timer) already closed it, which makes closing idempotent.
    /// </summary>
    Task<bool> CloseAsync(OccupancySession session, CancellationToken cancellationToken);

    Task<OccupancySession?> FindActiveByInstructorAsync(Guid instructorId, CancellationToken cancellationToken);

    Task<OccupancySession?> FindActiveByRoomAsync(Guid roomId, CancellationToken cancellationToken);

    /// <summary>Active sessions whose expected end is at or before <paramref name="now"/>, oldest first.</summary>
    Task<IReadOnlyList<OccupancySession>> FindExpiredActiveAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>Closed sessions that overlap the half-open interval [<paramref name="from"/>, <paramref name="to"/>).</summary>
    Task<IReadOnlyList<OccupancySession>> ListClosedOverlappingAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}

public interface IScheduleSlotRepository
{
    Task<ScheduleSlot?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<ScheduleSlot>> ListAsync(Guid? roomId, CancellationToken cancellationToken);

    Task AddAsync(ScheduleSlot slot, CancellationToken cancellationToken);

    /// <summary>True when a slot was deleted.</summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

public interface IUsageReportRepository
{
    Task AddAsync(UsageReport report, CancellationToken cancellationToken);

    Task<UsageReport?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<UsageReport>> ListRecentAsync(int limit, CancellationToken cancellationToken);
}

/// <summary>Read model for the room board (UC-2): one row per room including who occupies it.</summary>
public sealed record RoomStatusView(
    Guid RoomId,
    string Code,
    string Building,
    int Floor,
    int Capacity,
    RoomType RoomType,
    RoomStatus Status,
    string? OccupiedByName,
    InstructorTitle? OccupiedByTitle,
    DateTimeOffset? CheckInTime,
    DateTimeOffset? ExpectedEndTime);

public interface IRoomStatusQuery
{
    Task<IReadOnlyList<RoomStatusView>> ListAsync(CancellationToken cancellationToken);
}
