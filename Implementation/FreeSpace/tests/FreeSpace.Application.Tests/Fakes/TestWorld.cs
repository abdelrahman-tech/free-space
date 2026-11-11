using System.Security.Cryptography;
using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Application.Devices;
using FreeSpace.Application.Occupancy;
using FreeSpace.Application.Realtime;
using FreeSpace.Application.Reports;
using FreeSpace.Application.Rooms;
using FreeSpace.Application.Security;
using FreeSpace.Application.Users;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Tests.Fakes;

/// <summary>An instructor with an enrolled device and the matching private key.</summary>
internal sealed record Phone(Instructor Owner, Device Device, ECDsa Key, Actor Actor);

/// <summary>A complete application wired to in-memory fakes, one fresh instance per test.</summary>
internal sealed class TestWorld
{
    public const string BaseUrl = "https://freespace.college.edu";
    public const string AdminPassword = "Admin-Pass-123";
    public const string InstructorPassword = "Instructor-Pass-1";
    public const int FastIterations = PasswordHash.MinimumIterations;
    public static readonly DateTimeOffset Start = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    public ManualTimeProvider Clock { get; } = new(Start);
    public InMemoryUserRepository Users { get; } = new();
    public InMemoryPermissionRepository Permissions { get; } = new();
    public InMemoryDeviceRepository Devices { get; } = new();
    public InMemoryChallengeRepository Challenges { get; } = new();
    public InMemoryRoomRepository Rooms { get; } = new();
    public InMemoryOccupancyRepository Occupancy { get; }
    public InMemoryScheduleRepository Schedule { get; } = new();
    public InMemoryReportRepository Reports { get; } = new();
    public InMemoryRoomStatusQuery StatusQuery { get; }
    public RoomStatusPublisher Publisher { get; } = new();
    public HmacSessionTokenService Tokens { get; } = new(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray());
    public InMemoryTokenRevocationStore Revocations { get; }
    public InMemoryLoginThrottle Throttle { get; }

    public AuthService Auth { get; }
    public DeviceService DeviceService { get; }
    public OccupancyService OccupancyService { get; }
    public AutoCheckoutScheduler Scheduler { get; }
    public RoomService RoomService { get; }
    public ScheduleService ScheduleService { get; }
    public UserManagementService UserService { get; }
    public ReportService ReportService { get; }

    public Admin Admin { get; }
    public Actor AdminActor { get; }

    public TestWorld(IAttestationVerifier? attestation = null, DeviceOptions? deviceOptions = null, AutoCheckoutOptions? autoCheckoutOptions = null)
    {
        Occupancy = new InMemoryOccupancyRepository(Rooms);
        StatusQuery = new InMemoryRoomStatusQuery(Rooms, Users);
        Revocations = new InMemoryTokenRevocationStore(Clock);
        Throttle = new InMemoryLoginThrottle(Clock);
        AuthOptions authOptions = new(PasswordIterations: FastIterations);

        Auth = new AuthService(Users, Tokens, Revocations, Throttle, Clock, authOptions);
        DeviceService = new DeviceService(Devices, Challenges, attestation ?? new NoAttestationVerifier(), Clock, deviceOptions);
        OccupancyService = new OccupancyService(DeviceService, Rooms, Occupancy, Publisher, Clock);
        Scheduler = new AutoCheckoutScheduler(Occupancy, OccupancyService, Clock, autoCheckoutOptions);
        RoomService = new RoomService(Rooms, StatusQuery, Publisher, Clock, new RoomOptions(BaseUrl));
        ScheduleService = new ScheduleService(Schedule, Rooms);
        UserService = new UserManagementService(Users, Permissions, Devices, OccupancyService, Revocations, Clock, authOptions);
        ReportService = new ReportService(Schedule, Occupancy, Reports, Clock);

        Admin = AddAdmin("admin.root");
        AdminActor = ActorFor(Admin);
    }

    public static Actor ActorFor(User user) => Actor.From(user);

    public Admin AddAdmin(string username, params string[] permissionCodes)
    {
        IEnumerable<string> codes = permissionCodes.Length == 0 ? PermissionCodes.All : permissionCodes;
        Admin admin = new(Guid.CreateVersion7(), username, "Ada " + username, username + "@college.edu", PasswordHash.Create(AdminPassword, FastIterations),
            true, Start, "Student Affairs", codes.Select(code => new Permission(code)));
        Users.Seed(admin);
        return admin;
    }

    public Instructor AddInstructor(string username = "dr.smith", bool isActive = true, params string[] permissionCodes)
    {
        IEnumerable<string> codes = permissionCodes.Length == 0 ? PermissionCodes.InstructorDefaults : permissionCodes;
        Instructor instructor = new(Guid.CreateVersion7(), username, "Dr " + username, username + "@college.edu", PasswordHash.Create(InstructorPassword, FastIterations),
            isActive, Start, "EMP-" + username, InstructorTitle.Doctor, "Computer Science", codes.Select(code => new Permission(code)));
        Users.Seed(instructor);
        return instructor;
    }

    /// <summary>An instructor with a device (approved by default) whose key we hold.</summary>
    public Phone AddPhone(string username = "dr.smith", bool approved = true, params string[] permissionCodes)
    {
        Instructor instructor = AddInstructor(username, true, permissionCodes);
        return AddDeviceFor(instructor, approved);
    }

    public Phone AddDeviceFor(Instructor instructor, bool approved = true, bool revoked = false)
    {
        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Device device = Device.Enroll(instructor.Id, "Pixel", Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), false, Start);
        if (approved) device.Approve(Start);
        if (revoked) device.Revoke();
        Devices.AddAsync(device, CancellationToken.None).GetAwaiter().GetResult();
        return new Phone(instructor, device, key, ActorFor(instructor));
    }

    public LectureHall AddHall(string code = "A-101", int defaultMinutes = 90, bool qrActive = true, string building = "Main Building", int floor = 1)
    {
        Guid id = Guid.CreateVersion7();
        LectureHall hall = new(id, code, building, floor, 120, RoomStatus.Available, defaultMinutes, 0, false);
        QRCode qr = QRCode.Generate(id, BaseUrl, Start);
        if (!qrActive) qr.Deactivate();
        hall.AttachQrCode(qr);
        Rooms.Seed(hall);
        return hall;
    }

    public Lab AddLab(string code = "LAB-1")
    {
        Guid id = Guid.CreateVersion7();
        Lab lab = new(id, code, "Engineering", 2, 30, RoomStatus.Available, 60, 0, "Networks");
        lab.AttachQrCode(QRCode.Generate(id, BaseUrl, Start));
        Rooms.Seed(lab);
        return lab;
    }

    public static byte[] Sign(Phone phone, ScanChallenge challenge, string qrToken)
        => phone.Key.SignData(ScanMessage.Build(challenge.Nonce.Span, qrToken, phone.Device.Id), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    /// <summary>Issues a challenge through the service and signs it for <paramref name="qrToken"/>.</summary>
    public async Task<(Guid ChallengeId, byte[] Signature)> SignScanAsync(Phone phone, string qrToken)
    {
        ScanChallenge challenge = await DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        return (challenge.Id, Sign(phone, challenge, qrToken));
    }

    /// <summary>The full happy-path check-in of <paramref name="phone"/> into <paramref name="room"/>.</summary>
    public async Task<OccupancySession> CheckInAsync(Phone phone, Room room)
    {
        string token = room.QrCode!.Token;
        (Guid challengeId, byte[] signature) = await SignScanAsync(phone, token);
        return await OccupancyService.CheckInAsync(phone.Actor, token, phone.Device.Id, challengeId, signature, CancellationToken.None);
    }

    /// <summary>Seeds an open session straight into the fakes (mirrored into the room like the trigger would).</summary>
    public OccupancySession SeedSession(Room room, Instructor instructor, int minutes = 30, DateTimeOffset? at = null)
    {
        OccupancySession session = OccupancySession.Start(room.Id, instructor.Id, Guid.CreateVersion7(), at ?? Clock.GetUtcNow(), minutes);
        Occupancy.Seed(session);
        return session;
    }

    public EventProbe ProbeEvents() => new(this);

    public async Task<LoginResult> LoginAsAdminAsync() => await Auth.LoginAsync(Admin.Username, AdminPassword, CancellationToken.None);
}

/// <summary>Attestation verifier that returns a fixed answer and counts how often it was asked.</summary>
internal sealed class StubAttestationVerifier(bool result) : IAttestationVerifier
{
    public int CallCount { get; private set; }

    public Task<bool> VerifyAsync(byte[] attestation, string publicKeyBase64, CancellationToken cancellationToken)
    {
        CallCount++;
        return Task.FromResult(result);
    }
}

internal static class KeyFactory
{
    public static string NewPublicKeyBase64()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }
}

/// <summary>Collects every room-status event published while it was subscribed.</summary>
internal sealed class EventProbe
{
    private readonly TestWorld _world;
    private readonly IRoomStatusSubscription _subscription;

    public EventProbe(TestWorld world)
    {
        _world = world;
        _subscription = world.Publisher.Subscribe("probe");
    }

    /// <summary>Unsubscribing completes the channel, so the read ends deterministically after the buffered events.</summary>
    public async Task<List<RoomStatusChanged>> StopAndReadAsync()
    {
        _world.Publisher.Unsubscribe("probe");
        List<RoomStatusChanged> events = [];
        using CancellationTokenSource guard = new(TimeSpan.FromSeconds(5));
        await foreach (RoomStatusChanged change in _subscription.ReadAllAsync(guard.Token)) events.Add(change);
        return events;
    }
}

/// <summary>Runs a callback right after the active session is found, to simulate another request winning a race.</summary>
internal sealed class RacingOccupancyRepository(InMemoryOccupancyRepository inner) : IOccupancyRepository
{
    public Func<OccupancySession, Task>? AfterFindActiveByInstructor { get; set; }

    public Task OpenAsync(OccupancySession session, CancellationToken cancellationToken) => inner.OpenAsync(session, cancellationToken);
    public Task<bool> CloseAsync(OccupancySession session, CancellationToken cancellationToken) => inner.CloseAsync(session, cancellationToken);

    public async Task<OccupancySession?> FindActiveByInstructorAsync(Guid instructorId, CancellationToken cancellationToken)
    {
        OccupancySession? found = await inner.FindActiveByInstructorAsync(instructorId, cancellationToken);
        if (found is not null && AfterFindActiveByInstructor is { } callback) await callback(InMemoryOccupancyRepository.Clone(found)); // the rival request holds its own copy
        return found;
    }

    public Task<OccupancySession?> FindActiveByRoomAsync(Guid roomId, CancellationToken cancellationToken) => inner.FindActiveByRoomAsync(roomId, cancellationToken);
    public Task<IReadOnlyList<OccupancySession>> FindExpiredActiveAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => inner.FindExpiredActiveAsync(now, limit, cancellationToken);
    public Task<IReadOnlyList<OccupancySession>> ListClosedOverlappingAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) => inner.ListClosedOverlappingAsync(from, to, cancellationToken);
}
