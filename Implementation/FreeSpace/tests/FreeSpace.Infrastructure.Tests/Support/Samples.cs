using System.Security.Cryptography;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Persistence;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Support;

/// <summary>Builds valid domain objects with unique names so tests never collide on unique indexes.</summary>
internal static class Samples
{
    /// <summary>Whole-microsecond instant, so values survive a round trip through timestamptz unchanged.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly PasswordHash SharedHash = PasswordHash.Create("correct-horse-battery", PasswordHash.MinimumIterations);

    public static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..10];

    public static Permission Permission(string code) => new(code, code + " description");

    public static Instructor Instructor(string? username = null, string? email = null, string? employeeId = null, InstructorTitle title = InstructorTitle.Doctor,
        string? department = "Computer Science", bool isActive = true, IEnumerable<Permission>? permissions = null, string fullName = "Dr. Sample")
        => new(Guid.CreateVersion7(), username ?? Unique("inst."), fullName, email, SharedHash, isActive, Now, employeeId ?? Unique("E"), title, department, permissions);

    public static Admin Admin(string? username = null, string? email = null, string? office = "Student Affairs", bool isActive = true, IEnumerable<Permission>? permissions = null, string fullName = "Admin Sample")
        => new(Guid.CreateVersion7(), username ?? Unique("adm."), fullName, email, SharedHash, isActive, Now, office, permissions);

    public static Device Device(Guid instructorId, string? label = "Phone", DeviceStatus status = DeviceStatus.Pending, bool attestationVerified = false)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        DateTimeOffset? approvedAt = status == DeviceStatus.Approved ? Now : null;
        return new Device(Guid.CreateVersion7(), instructorId, label, publicKey, "ECDSA_P256", Domain.Devices.Device.ComputeFingerprint(publicKey), attestationVerified, status, Now, approvedAt);
    }

    public static LectureHall Hall(string? code = null, string building = "Main", int floor = 1, int capacity = 200, bool amphitheater = false, int defaultMinutes = 60)
        => new(Guid.CreateVersion7(), code ?? Unique("H"), building, floor, capacity, RoomStatus.Available, defaultMinutes, 0, amphitheater);

    public static Lab Lab(string? code = null, string building = "Main", int floor = 2, int capacity = 40, string? labType = "Computer", int defaultMinutes = 90)
        => new(Guid.CreateVersion7(), code ?? Unique("L"), building, floor, capacity, RoomStatus.Available, defaultMinutes, 0, labType);

    public static QRCode Qr(Guid roomId, string? token = null)
    {
        string resolvedToken = token ?? Unique("qr-token-");
        return new QRCode(Guid.CreateVersion7(), roomId, resolvedToken, "https://freespace.example/scan.html?t=" + resolvedToken, Now, true);
    }

    public static ScanChallenge Challenge(Guid deviceId, TimeSpan? lifetime = null, DateTimeOffset? issuedAt = null)
    {
        DateTimeOffset issued = issuedAt ?? Now;
        return new ScanChallenge(Guid.CreateVersion7(), deviceId, RandomNumberGenerator.GetBytes(32), issued, issued + (lifetime ?? TimeSpan.FromMinutes(2)), false);
    }

    public static ScheduleSlot Slot(Guid roomId, DayOfWeek day = DayOfWeek.Monday, int startHour = 10, int durationMinutes = 90, string? course = "CS101",
        string from = "2026-10-01", string to = "2026-12-31")
        => new(Guid.CreateVersion7(), roomId, day, new TimeOnly(startHour, 0), new TimeOnly(startHour, 0).AddMinutes(durationMinutes), course, DateOnly.Parse(from), DateOnly.Parse(to));
}

/// <summary>Gives every test its own migrated database (cloned from the template in milliseconds) and a pool on it.</summary>
public abstract class DatabaseTestBase : IAsyncLifetime
{
    private TemporaryDatabase? _database;

    protected PgDataSource Source { get; private set; } = null!;

    protected PostgresUserRepository Users => new(Source);
    protected PostgresPermissionRepository Permissions => new(Source);
    protected PostgresDeviceRepository Devices => new(Source);
    protected PostgresScanChallengeRepository Challenges => new(Source);
    protected PostgresRoomRepository Rooms => new(Source);
    protected PostgresOccupancyRepository Occupancy => new(Source);
    protected PostgresScheduleSlotRepository Slots => new(Source);
    protected PostgresUsageReportRepository Reports => new(Source);
    protected PostgresRoomStatusQuery StatusQuery => new(Source);

    public async Task InitializeAsync()
    {
        _database = await TemporaryDatabase.CreateMigratedAsync();
        Source = new PgDataSource(_database.Settings with { MaximumPoolSize = 12 });
    }

    public async Task DisposeAsync()
    {
        if (Source is not null) await Source.DisposeAsync();
        if (_database is not null) await _database.DisposeAsync();
    }

    protected static CancellationToken None => CancellationToken.None;

    /// <summary>Inserts an instructor with an approved device and returns both.</summary>
    protected async Task<(Instructor Instructor, Device Device)> SeedInstructorWithDeviceAsync(string? username = null)
    {
        Instructor instructor = Samples.Instructor(username);
        await Users.AddAsync(instructor, None);
        Device device = Samples.Device(instructor.Id, status: DeviceStatus.Approved);
        await Devices.AddAsync(device, None);
        return (instructor, device);
    }

    protected async Task<Room> SeedRoomAsync(Room? room = null)
    {
        Room toAdd = room ?? Samples.Hall();
        await Rooms.AddAsync(toAdd, None);
        return toAdd;
    }
}
