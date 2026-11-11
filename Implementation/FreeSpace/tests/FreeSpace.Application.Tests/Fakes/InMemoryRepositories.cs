using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Tests.Fakes;

// Every fake stores private copies and hands out fresh copies, exactly like a database. A service that forgets to call
// UpdateAsync therefore loses its change in the tests instead of "working" through a shared object reference.

internal sealed class InMemoryUserRepository : IUserRepository
{
    private readonly Dictionary<Guid, User> _users = [];

    public int UpdateCount { get; private set; }

    public static User Clone(User user) => user switch
    {
        Instructor instructor => new Instructor(instructor.Id, instructor.Username, instructor.FullName, instructor.Email, instructor.PasswordHash,
            instructor.IsActive, instructor.CreatedAt, instructor.EmployeeId, instructor.Title, instructor.Department, instructor.Permissions),
        Admin admin => new Admin(admin.Id, admin.Username, admin.FullName, admin.Email, admin.PasswordHash, admin.IsActive, admin.CreatedAt, admin.Office, admin.Permissions),
        _ => throw new NotSupportedException(),
    };

    public void Seed(User user) => _users[user.Id] = Clone(user);

    public Task<User?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
        => Task.FromResult(_users.TryGetValue(id, out User? user) ? Clone(user) : null);

    public Task<User?> FindByUsernameAsync(string username, CancellationToken cancellationToken)
        => Task.FromResult(_users.Values.FirstOrDefault(user => string.Equals(user.Username, username?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } found ? Clone(found) : null);

    public Task<IReadOnlyList<User>> ListAsync(UserType? type, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<User>>(_users.Values.Where(user => type is null || user.UserType == type).Select(Clone).ToList());

    public Task AddAsync(User user, CancellationToken cancellationToken)
    {
        if (_users.Values.Any(existing => string.Equals(existing.Username, user.Username, StringComparison.OrdinalIgnoreCase)))
            throw new ConflictException("Duplicate username.");
        _users[user.Id] = Clone(user);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(User user, CancellationToken cancellationToken)
    {
        if (!_users.ContainsKey(user.Id)) throw new InvalidOperationException("Updating a user that was never added.");
        _users[user.Id] = Clone(user);
        UpdateCount++;
        return Task.CompletedTask;
    }

    public Task<int> CountActiveWithPermissionAsync(string permissionCode, Guid excludingUserId, CancellationToken cancellationToken)
        => Task.FromResult(_users.Values.Count(user => user.Id != excludingUserId && user.IsActive && user.HasPermission(permissionCode)));
}

internal sealed class InMemoryPermissionRepository : IPermissionRepository
{
    public Task<IReadOnlyList<Permission>> ListAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Permission>>(PermissionCodes.All.Select(code => new Permission(code, code + " permission")).ToList());
}

internal sealed class InMemoryDeviceRepository : IDeviceRepository
{
    private readonly Dictionary<Guid, Device> _devices = [];

    public static Device Clone(Device device) => new(device.Id, device.InstructorId, device.Label, device.PublicKey, device.KeyAlgorithm,
        device.KeyFingerprint, device.AttestationVerified, device.Status, device.EnrolledAt, device.ApprovedAt);

    public Task<Device?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
        => Task.FromResult(_devices.TryGetValue(id, out Device? device) ? Clone(device) : null);

    public Task<Device?> FindByFingerprintAsync(string keyFingerprint, CancellationToken cancellationToken)
        => Task.FromResult(_devices.Values.FirstOrDefault(device => device.KeyFingerprint == keyFingerprint) is { } found ? Clone(found) : null);

    public Task<IReadOnlyList<Device>> ListAsync(DeviceStatus? status, Guid? instructorId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Device>>(_devices.Values
            .Where(device => (status is null || device.Status == status) && (instructorId is null || device.InstructorId == instructorId))
            .Select(Clone).ToList());

    public Task AddAsync(Device device, CancellationToken cancellationToken)
    {
        if (_devices.Values.Any(existing => existing.KeyFingerprint == device.KeyFingerprint)) throw new ConflictException("Duplicate key.");
        _devices[device.Id] = Clone(device);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Device device, CancellationToken cancellationToken)
    {
        if (!_devices.ContainsKey(device.Id)) throw new InvalidOperationException("Updating a device that was never added.");
        _devices[device.Id] = Clone(device);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryChallengeRepository : IScanChallengeRepository
{
    private readonly Dictionary<Guid, ScanChallenge> _challenges = [];
    private readonly object _gate = new();

    public int Count => _challenges.Count;

    private static ScanChallenge Clone(ScanChallenge challenge)
        => new(challenge.Id, challenge.DeviceId, challenge.Nonce.ToArray(), challenge.IssuedAt, challenge.ExpiresAt, challenge.Consumed);

    public Task AddAsync(ScanChallenge challenge, CancellationToken cancellationToken)
    {
        lock (_gate) _challenges[challenge.Id] = Clone(challenge);
        return Task.CompletedTask;
    }

    public Task<ScanChallenge?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        lock (_gate) return Task.FromResult(_challenges.TryGetValue(id, out ScanChallenge? challenge) ? Clone(challenge) : null);
    }

    public Task<bool> TryConsumeAsync(Guid challengeId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_challenges.TryGetValue(challengeId, out ScanChallenge? challenge) || !challenge.IsValid(now)) return Task.FromResult(false);
            challenge.Consume();
            return Task.FromResult(true);
        }
    }

    public Task<int> DeleteExpiredAsync(DateTimeOffset expiredBefore, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Guid[] expired = _challenges.Values.Where(challenge => challenge.ExpiresAt < expiredBefore).Select(challenge => challenge.Id).ToArray();
            foreach (Guid id in expired) _challenges.Remove(id);
            return Task.FromResult(expired.Length);
        }
    }
}

internal sealed class InMemoryRoomRepository : IRoomRepository
{
    private readonly Dictionary<Guid, Room> _rooms = [];
    private readonly HashSet<Guid> _roomsWithHistory = [];

    public int UpdateCount { get; private set; }

    public static Room Clone(Room room, RoomStatus? status = null, OccupancySession? session = null, long? version = null)
    {
        OccupancySession? currentSession = session ?? (status == RoomStatus.Available ? null : room.GetCurrentSession() is { } existing ? InMemoryOccupancyRepository.Clone(existing) : null);
        RoomStatus effectiveStatus = status ?? room.Status;
        long effectiveVersion = version ?? room.Version;
        Room copy = room switch
        {
            LectureHall hall => new LectureHall(room.Id, room.Code, room.Building, room.Floor, room.Capacity, effectiveStatus, room.DefaultDurationMinutes, effectiveVersion, hall.IsAmphitheater, currentSession),
            Lab lab => new Lab(room.Id, room.Code, room.Building, room.Floor, room.Capacity, effectiveStatus, room.DefaultDurationMinutes, effectiveVersion, lab.LabType, currentSession),
            _ => throw new NotSupportedException(),
        };
        if (room.QrCode is { } qr)
            copy.AttachQrCode(new QRCode(qr.Id, qr.RoomId, qr.Token, qr.Payload, qr.GeneratedAt, qr.IsActive));
        return copy;
    }

    public void Seed(Room room) => _rooms[room.Id] = Clone(room);

    public void MarkHasHistory(Guid roomId) => _roomsWithHistory.Add(roomId);

    /// <summary>Stand-in for the database trigger that mirrors the active session into rooms.status.</summary>
    public void MarkOccupied(Guid roomId, OccupancySession session) => _rooms[roomId] = Clone(_rooms[roomId], RoomStatus.Occupied, InMemoryOccupancyRepository.Clone(session), _rooms[roomId].Version + 1);

    public void MarkAvailable(Guid roomId) { if (_rooms.TryGetValue(roomId, out Room? room)) _rooms[roomId] = Clone(room, RoomStatus.Available, null, room.Version + 1); }

    public Task<Room?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
        => Task.FromResult(_rooms.TryGetValue(id, out Room? room) ? Clone(room) : null);

    public Task<Room?> FindByCodeAsync(string code, CancellationToken cancellationToken)
        => Task.FromResult(_rooms.Values.FirstOrDefault(room => string.Equals(room.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } found ? Clone(found) : null);

    public Task<Room?> FindByQrTokenAsync(string token, CancellationToken cancellationToken)
        => Task.FromResult(_rooms.Values.FirstOrDefault(room => room.QrCode is not null && room.QrCode.Token == token) is { } found ? Clone(found) : null);

    public Task<IReadOnlyList<Room>> ListAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Room>>(_rooms.Values.Select(room => Clone(room)).ToList());

    public Task AddAsync(Room room, CancellationToken cancellationToken)
    {
        if (_rooms.Values.Any(existing => string.Equals(existing.Code, room.Code, StringComparison.OrdinalIgnoreCase))) throw new ConflictException("Duplicate room code.");
        _rooms[room.Id] = Clone(room);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Room room, CancellationToken cancellationToken)
    {
        if (!_rooms.ContainsKey(room.Id)) throw new InvalidOperationException("Updating a room that was never added.");
        if (_rooms.Values.Any(other => other.Id != room.Id && string.Equals(other.Code, room.Code, StringComparison.OrdinalIgnoreCase))) throw new ConflictException("Duplicate room code.");
        _rooms[room.Id] = Clone(room);
        UpdateCount++;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (_roomsWithHistory.Contains(id)) throw new ConflictException("The room has usage history.");
        return Task.FromResult(_rooms.Remove(id));
    }
}

internal sealed class InMemoryOccupancyRepository(InMemoryRoomRepository rooms) : IOccupancyRepository
{
    private readonly Dictionary<Guid, OccupancySession> _sessions = [];

    /// <summary>Sessions whose CloseAsync must fail with an exception (to test that one bad row does not stop the timer).</summary>
    public HashSet<Guid> ThrowOnClose { get; } = [];

    public int OpenCount { get; private set; }

    public static OccupancySession Clone(OccupancySession session) => new(session.Id, session.RoomId, session.InstructorId, session.DeviceId,
        session.CheckInTime, session.ExpectedEndTime, session.CheckOutTime, session.CheckOutType);

    /// <summary>Adds a session directly (closed or active) and mirrors it into the room like the trigger would.</summary>
    public void Seed(OccupancySession session)
    {
        _sessions[session.Id] = Clone(session);
        if (session.IsActive()) rooms.MarkOccupied(session.RoomId, session);
    }

    public IReadOnlyList<OccupancySession> All => _sessions.Values.Select(Clone).ToList();

    public Task OpenAsync(OccupancySession session, CancellationToken cancellationToken)
    {
        if (_sessions.Values.Any(other => other.IsActive() && other.RoomId == session.RoomId)) throw new RoomNotAvailableException(session.RoomId);
        if (_sessions.Values.Any(other => other.IsActive() && other.InstructorId == session.InstructorId)) throw new ConflictException("Instructor already checked in.");
        _sessions[session.Id] = Clone(session);
        rooms.MarkOccupied(session.RoomId, session);
        OpenCount++;
        return Task.CompletedTask;
    }

    public Task<bool> CloseAsync(OccupancySession session, CancellationToken cancellationToken)
    {
        if (ThrowOnClose.Contains(session.Id)) throw new InvalidOperationException("Simulated database failure.");
        if (session.IsActive()) throw new ArgumentException("CloseAsync needs a closed session.", nameof(session));
        if (!_sessions.TryGetValue(session.Id, out OccupancySession? stored) || !stored.IsActive()) return Task.FromResult(false);
        stored.Close(session.CheckOutType!.Value, session.CheckOutTime!.Value);
        rooms.MarkAvailable(session.RoomId);
        return Task.FromResult(true);
    }

    public Task<OccupancySession?> FindActiveByInstructorAsync(Guid instructorId, CancellationToken cancellationToken)
        => Task.FromResult(_sessions.Values.FirstOrDefault(session => session.IsActive() && session.InstructorId == instructorId) is { } found ? Clone(found) : null);

    public Task<OccupancySession?> FindActiveByRoomAsync(Guid roomId, CancellationToken cancellationToken)
        => Task.FromResult(_sessions.Values.FirstOrDefault(session => session.IsActive() && session.RoomId == roomId) is { } found ? Clone(found) : null);

    public Task<IReadOnlyList<OccupancySession>> FindExpiredActiveAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<OccupancySession>>(_sessions.Values.Where(session => session.IsExpired(now)).OrderBy(session => session.ExpectedEndTime).Take(limit).Select(Clone).ToList());

    public Task<IReadOnlyList<OccupancySession>> ListClosedOverlappingAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<OccupancySession>>(_sessions.Values
            .Where(session => !session.IsActive() && session.CheckInTime < to && session.CheckOutTime > from).Select(Clone).ToList());
}

internal sealed class InMemoryScheduleRepository : IScheduleSlotRepository
{
    private readonly Dictionary<Guid, ScheduleSlot> _slots = [];

    public Task<ScheduleSlot?> FindByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_slots.GetValueOrDefault(id));

    public Task<IReadOnlyList<ScheduleSlot>> ListAsync(Guid? roomId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ScheduleSlot>>(_slots.Values.Where(slot => roomId is null || slot.RoomId == roomId).ToList());

    public Task AddAsync(ScheduleSlot slot, CancellationToken cancellationToken) { _slots[slot.Id] = slot; return Task.CompletedTask; }

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_slots.Remove(id));
}

internal sealed class InMemoryReportRepository : IUsageReportRepository
{
    private readonly List<UsageReport> _reports = [];

    public Task AddAsync(UsageReport report, CancellationToken cancellationToken) { _reports.Add(report); return Task.CompletedTask; }

    public Task<UsageReport?> FindByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_reports.FirstOrDefault(report => report.Id == id));

    public Task<IReadOnlyList<UsageReport>> ListRecentAsync(int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<UsageReport>>(_reports.OrderByDescending(report => report.GeneratedAt).Take(limit).ToList());
}

/// <summary>Builds the board read model from the room and session fakes.</summary>
internal sealed class InMemoryRoomStatusQuery(InMemoryRoomRepository rooms, InMemoryUserRepository users) : IRoomStatusQuery
{
    public async Task<IReadOnlyList<RoomStatusView>> ListAsync(CancellationToken cancellationToken)
    {
        List<RoomStatusView> views = [];
        foreach (Room room in await rooms.ListAsync(cancellationToken))
        {
            OccupancySession? session = room.GetCurrentSession();
            Instructor? occupant = session is null ? null : await users.FindByIdAsync(session.InstructorId, cancellationToken) as Instructor;
            views.Add(new RoomStatusView(room.Id, room.Code, room.Building, room.Floor, room.Capacity, room.RoomType, room.Status,
                occupant?.FullName, occupant?.Title, session?.CheckInTime, session?.ExpectedEndTime));
        }
        return views;
    }
}
