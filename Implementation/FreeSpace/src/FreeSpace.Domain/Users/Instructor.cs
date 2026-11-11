using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Usage;

namespace FreeSpace.Domain.Users;

/// <summary>A doctor or teaching assistant who checks in to rooms. Owns enrolled devices (composition).</summary>
public sealed class Instructor : User
{
    public const int MaximumEmployeeIdLength = 32;
    public const int MaximumDepartmentLength = 100;

    private readonly List<Device> _devices = [];
    private readonly List<OccupancySession> _sessions = [];

    public Instructor(
        Guid id,
        string username,
        string fullName,
        string? email,
        PasswordHash passwordHash,
        bool isActive,
        DateTimeOffset createdAt,
        string employeeId,
        InstructorTitle title,
        string? department,
        IEnumerable<Permission>? permissions = null)
        : base(id, username, fullName, email, passwordHash, isActive, createdAt, permissions)
    {
        EmployeeId = Guard.RequiredText(employeeId, nameof(employeeId), MaximumEmployeeIdLength);
        Title = Enum.IsDefined(title)
            ? title
            : throw new DomainValidationException(nameof(title), "title is not a known instructor title.");
        Department = Guard.OptionalText(department, nameof(department), MaximumDepartmentLength);
    }

    public string EmployeeId { get; }

    public InstructorTitle Title { get; }

    public string? Department { get; }

    public IReadOnlyList<Device> Devices => _devices.AsReadOnly();

    public override UserType UserType => UserType.Instructor;

    /// <summary>Attaches an enrolled device; it must belong to this instructor and have a unique key fingerprint.</summary>
    public void AddDevice(Device device)
    {
        Guard.NotNull(device, nameof(device));
        if (device.InstructorId != Id)
            throw new DomainValidationException(nameof(device), "Device belongs to a different instructor.");
        if (_devices.Any(existing => existing.Id == device.Id || existing.KeyFingerprint == device.KeyFingerprint))
            throw new InvalidStateException("This device (or public key) is already enrolled for the instructor.");
        _devices.Add(device);
    }

    /// <summary>True when at least one enrolled device is approved and therefore usable for scanning.</summary>
    public bool HasUsableDevice() => _devices.Any(device => device.IsUsable());

    /// <summary>Attaches a session from the instructor's history (used to answer <see cref="GetActiveSession"/>).</summary>
    public void AttachSession(OccupancySession session)
    {
        Guard.NotNull(session, nameof(session));
        if (session.InstructorId != Id)
            throw new DomainValidationException(nameof(session), "Session belongs to a different instructor.");
        if (_sessions.Any(existing => existing.Id == session.Id))
            throw new InvalidStateException("Session is already attached.");
        _sessions.Add(session);
    }

    /// <summary>The single session without a check-out time, or null. More than one is a corrupted state.</summary>
    public OccupancySession? GetActiveSession()
    {
        List<OccupancySession> active = _sessions.Where(session => session.IsActive()).ToList();
        return active.Count switch
        {
            0 => null,
            1 => active[0],
            _ => throw new InvalidStateException("An instructor cannot have more than one active session."),
        };
    }
}
