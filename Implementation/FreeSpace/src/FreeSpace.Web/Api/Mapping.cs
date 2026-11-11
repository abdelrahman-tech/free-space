using FreeSpace.Application.Abstractions;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;

namespace FreeSpace.Web.Api;

/// <summary>Domain → wire mapping. The only place that decides which fields leave the server.</summary>
internal static class Mapping
{
    public static UserDto ToDto(User user)
    {
        string[] permissions = user.Permissions.Select(permission => permission.Code).Order(StringComparer.Ordinal).ToArray();
        return user switch
        {
            Instructor instructor => new UserDto(user.Id, user.Username, user.FullName, user.Email, user.UserType, user.IsActive, user.CreatedAt,
                permissions, instructor.EmployeeId, instructor.Title, instructor.Department, null),
            Admin admin => new UserDto(user.Id, user.Username, user.FullName, user.Email, user.UserType, user.IsActive, user.CreatedAt,
                permissions, null, null, null, admin.Office),
            _ => new UserDto(user.Id, user.Username, user.FullName, user.Email, user.UserType, user.IsActive, user.CreatedAt,
                permissions, null, null, null, null),
        };
    }

    public static RoomStatusDto ToDto(RoomStatusView view)
        => new(view.RoomId, view.Code, view.Building, view.Floor, view.Capacity, view.RoomType, view.Status,
            view.OccupiedByName, view.OccupiedByTitle, view.CheckInTime, view.ExpectedEndTime);

    public static QrCodeDto ToDto(QRCode qr) => new(qr.Id, qr.Token, qr.Payload, qr.GeneratedAt, qr.IsActive);

    public static RoomDto ToDto(Room room) => new(room.Id, room.Code, room.Building, room.Floor, room.Capacity, room.RoomType, room.Status,
        room.DefaultDurationMinutes,
        room is LectureHall hall ? hall.IsAmphitheater : null,
        room is Lab lab ? lab.LabType : null,
        room.QrCode is { } qr ? ToDto(qr) : null);

    public static ScheduleSlotDto ToDto(ScheduleSlot slot) => new(slot.Id, slot.RoomId, slot.DayOfWeek, slot.StartTime, slot.EndTime,
        slot.DurationMinutes(), slot.CourseCode, slot.EffectiveFrom, slot.EffectiveTo);

    public static DeviceDto ToDto(Device device) => new(device.Id, device.InstructorId, device.Label, device.KeyFingerprint, device.KeyAlgorithm,
        device.AttestationVerified, device.Status, device.EnrolledAt, device.ApprovedAt);

    public static ChallengeDto ToDto(ScanChallenge challenge) => new(challenge.Id, challenge.DeviceId, challenge.Nonce.ToArray(), challenge.IssuedAt, challenge.ExpiresAt);

    public static OccupancyDto ToDto(OccupancySession session, Room? room) => new(session.Id, session.RoomId, room?.Code, room?.Building, room?.Floor,
        session.CheckInTime, session.ExpectedEndTime, session.CheckOutTime, session.CheckOutType);

    public static ReportDto ToDto(UsageReport report) => new(report.Id, report.PeriodStart, report.PeriodEnd, report.GeneratedAt,
        report.TotalScheduledMinutes(), report.TotalActualMinutes(), report.UtilizationRate(),
        report.Entries.Select(entry => new ReportEntryDto(entry.RoomId, entry.Date, entry.ScheduledMinutes, entry.ActualMinutes, entry.VarianceMinutes())).ToList());

    public static ReportSummaryDto ToSummary(UsageReport report) => new(report.Id, report.PeriodStart, report.PeriodEnd, report.GeneratedAt,
        report.Entries.Count, report.TotalScheduledMinutes(), report.TotalActualMinutes(), report.UtilizationRate());

    public static RoomEventDto ToDto(RoomStatusChanged change) => new(change.RoomId, change.RoomCode, change.Status, change.ChangedAt);
}
