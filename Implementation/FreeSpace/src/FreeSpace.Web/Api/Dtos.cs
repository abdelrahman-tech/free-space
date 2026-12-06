using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;

namespace FreeSpace.Web.Api;

// ---- requests -------------------------------------------------------------------------------------------------------
// Properties are nullable where a client can omit them: the domain layer reports a precise validation error for each.

public sealed record LoginRequest(string? Username, string? Password);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

public sealed record RoomRequest(RoomType RoomType, string? Code, string? Building, int Floor, int Capacity, int DefaultDurationMinutes,
    bool IsAmphitheater = false, string? LabType = null);

public sealed record ScheduleSlotRequest(Guid RoomId, DayOfWeek DayOfWeek, TimeOnly StartTime, TimeOnly EndTime, string? CourseCode,
    DateOnly EffectiveFrom, DateOnly EffectiveTo);

public sealed record EnrollDeviceRequest(string? PublicKey, string? Label);

public sealed record CheckInRequest(string? QrToken, Guid DeviceId, Guid ChallengeId, byte[]? Signature);

public sealed record CreateUserRequest(UserType UserType, string? Username, string? FullName, string? Email, string? Password,
    string? EmployeeId = null, InstructorTitle? Title = null, string? Department = null, string? Office = null, string[]? PermissionCodes = null);

public sealed record UpdateUserRequest(string? FullName, string? Email);

public sealed record SetPermissionsRequest(string[]? PermissionCodes);

public sealed record ResetPasswordRequest(string? NewPassword);

public sealed record GenerateReportRequest(DateOnly From, DateOnly To);

// ---- responses ------------------------------------------------------------------------------------------------------
// Deliberately no password hashes, no public keys, no nonces except where a client needs them to sign.

public sealed record UserDto(Guid Id, string Username, string FullName, string? Email, UserType UserType, bool IsActive,
    DateTimeOffset CreatedAt, IReadOnlyList<string> Permissions, string? EmployeeId, InstructorTitle? Title, string? Department, string? Office);

public sealed record SessionDto(UserDto User, DateTimeOffset ExpiresAt);

public sealed record RoomStatusDto(Guid Id, string Code, string Building, int Floor, int Capacity, RoomType RoomType, RoomStatus Status,
    string? OccupiedByName, InstructorTitle? OccupiedByTitle, DateTimeOffset? OccupiedSince, DateTimeOffset? OccupiedUntil);

public sealed record QrCodeDto(Guid Id, string Token, string Payload, DateTimeOffset GeneratedAt, bool IsActive);

public sealed record RoomDto(Guid Id, string Code, string Building, int Floor, int Capacity, RoomType RoomType, RoomStatus Status,
    int DefaultDurationMinutes, bool? IsAmphitheater, string? LabType, QrCodeDto? QrCode);

public sealed record ScheduleSlotDto(Guid Id, Guid RoomId, DayOfWeek DayOfWeek, TimeOnly StartTime, TimeOnly EndTime, int DurationMinutes,
    string? CourseCode, DateOnly EffectiveFrom, DateOnly EffectiveTo);

public sealed record DeviceDto(Guid Id, Guid InstructorId, string? Label, string KeyFingerprint, string KeyAlgorithm, bool AttestationVerified,
    DeviceStatus Status, DateTimeOffset EnrolledAt, DateTimeOffset? ApprovedAt);

public sealed record ChallengeDto(Guid ChallengeId, Guid DeviceId, byte[] Nonce, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

public sealed record OccupancyDto(Guid SessionId, Guid RoomId, string? RoomCode, string? Building, int? Floor, DateTimeOffset CheckInTime,
    DateTimeOffset ExpectedEndTime, DateTimeOffset? CheckOutTime, CheckOutType? CheckOutType);

public sealed record CurrentOccupancyDto(OccupancyDto? Session);

public sealed record PermissionDto(string Code, string? Description);

public sealed record ReportEntryDto(Guid RoomId, DateOnly Date, int ScheduledMinutes, int ActualMinutes, int VarianceMinutes);

public sealed record ReportDto(Guid Id, DateOnly PeriodStart, DateOnly PeriodEnd, DateTimeOffset GeneratedAt, int TotalScheduledMinutes,
    int TotalActualMinutes, double UtilizationRate, IReadOnlyList<ReportEntryDto> Entries);

public sealed record ReportSummaryDto(Guid Id, DateOnly PeriodStart, DateOnly PeriodEnd, DateTimeOffset GeneratedAt, int EntryCount,
    int TotalScheduledMinutes, int TotalActualMinutes, double UtilizationRate);

public sealed record RoomEventDto(Guid RoomId, string RoomCode, RoomStatus Status, DateTimeOffset ChangedAt);

public sealed record HealthDto(string Status, string Database);
