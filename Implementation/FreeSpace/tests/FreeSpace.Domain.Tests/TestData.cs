using System.Security.Cryptography;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

/// <summary>Shared builders so each test states only the value it is probing.</summary>
internal static class TestData
{
    public const string ValidPassword = "Correct-Horse-7";

    public static readonly DateTimeOffset Now = new(2026, 10, 31, 9, 0, 0, TimeSpan.Zero);

    /// <summary>One cheap hash (minimum iterations) shared by tests that do not care about the password itself.</summary>
    public static readonly PasswordHash SharedPasswordHash = PasswordHash.Create(ValidPassword, PasswordHash.MinimumIterations);

    public static string Repeat(char character, int count) => new(character, count);

    public static void AssertStartsWith(string expectedPrefix, string actual)
        => Assert.True(actual.StartsWith(expectedPrefix, StringComparison.Ordinal), $"Expected \"{actual}\" to start with \"{expectedPrefix}\".");

    public static void AssertDoesNotContainText(string unexpectedText, string actual)
        => Assert.False(actual.Contains(unexpectedText, StringComparison.Ordinal), $"Text should not contain \"{unexpectedText}\".");

    /// <summary>The parameter name carried by the <see cref="DomainValidationException"/> that <paramref name="action"/> throws.</summary>
    public static string ValidationParameter(Action action) => Assert.Throws<DomainValidationException>(action).ParameterName;

    public static PasswordHash FastPasswordHash(string password = ValidPassword) => PasswordHash.Create(password, PasswordHash.MinimumIterations);

    public static (ECDsa PrivateKey, string PublicKeyBase64) NewKeyPair()
    {
        ECDsa privateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (privateKey, Convert.ToBase64String(privateKey.ExportSubjectPublicKeyInfo()));
    }

    public static string NewPublicKeyBase64()
    {
        (ECDsa privateKey, string publicKey) = NewKeyPair();
        privateKey.Dispose();
        return publicKey;
    }

    public static Admin NewAdmin(
        string username = "admin.sara",
        string fullName = "Sara Admin",
        string? email = "sara@college.edu",
        PasswordHash? passwordHash = null,
        bool isActive = true,
        string? office = "Student Affairs",
        IEnumerable<Permission>? permissions = null,
        Guid? id = null)
        => new(id ?? Guid.CreateVersion7(), username, fullName, email, passwordHash ?? SharedPasswordHash, isActive, Now, office, permissions);

    public static Instructor NewInstructor(
        Guid? id = null,
        string username = "dr.ahmed",
        string fullName = "Ahmed Hassan",
        string? email = "ahmed@college.edu",
        string employeeId = "EMP-001",
        InstructorTitle title = InstructorTitle.Doctor,
        string? department = "Computer Science",
        bool isActive = true,
        IEnumerable<Permission>? permissions = null)
        => new(id ?? Guid.CreateVersion7(), username, fullName, email, SharedPasswordHash, isActive, Now, employeeId, title, department, permissions);

    public static Device NewPendingDevice(Guid instructorId, string? publicKeyBase64 = null, string? label = "Pixel 9")
        => Device.Enroll(instructorId, label, publicKeyBase64 ?? NewPublicKeyBase64(), attestationVerified: false, Now);

    public static Device NewApprovedDevice(Guid instructorId)
    {
        Device device = NewPendingDevice(instructorId);
        device.Approve(Now);
        return device;
    }

    public static LectureHall NewLectureHall(
        Guid? id = null,
        string code = "A-101",
        string building = "Main Building",
        int floor = 1,
        int capacity = 120,
        RoomStatus status = RoomStatus.Available,
        int defaultDurationMinutes = 90,
        long version = 0,
        bool isAmphitheater = false,
        OccupancySession? currentSession = null)
        => new(id ?? Guid.CreateVersion7(), code, building, floor, capacity, status, defaultDurationMinutes, version, isAmphitheater, currentSession);

    public static Lab NewLab(
        Guid? id = null,
        string code = "LAB-3",
        string building = "Engineering",
        int floor = 2,
        int capacity = 30,
        RoomStatus status = RoomStatus.Available,
        int defaultDurationMinutes = 60,
        long version = 0,
        string? labType = "Computer",
        OccupancySession? currentSession = null)
        => new(id ?? Guid.CreateVersion7(), code, building, floor, capacity, status, defaultDurationMinutes, version, labType, currentSession);

    public static OccupancySession NewActiveSession(Guid roomId, Guid? instructorId = null, DateTimeOffset? checkIn = null, int durationMinutes = 90)
        => OccupancySession.Start(roomId, instructorId ?? Guid.CreateVersion7(), Guid.CreateVersion7(), checkIn ?? Now, durationMinutes);
}
