using System.Security.Cryptography;
using FreeSpace.Domain.Devices;
using FreeSpace.TestKit;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Users;
using FreeSpace.Web.Api;

namespace FreeSpace.Web.Tests.Support;

/// <summary>An enrolled browser/phone key pair that can answer scan challenges, exactly as the web UI's WebCrypto code does.</summary>
public sealed class TestPhone : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public ApiClient Client { get; }

    public UserDto Instructor { get; }

    public Guid DeviceId { get; private set; }

    public string PublicKeyBase64 => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    public TestPhone(ApiClient client, UserDto instructor)
    {
        Client = client;
        Instructor = instructor;
    }

    public async Task<DeviceDto> EnrollAsync(string label = "Test phone")
    {
        ApiResponse response = await Client.PostAsync("/api/devices", new EnrollDeviceRequest(PublicKeyBase64, label));
        Assert.Equal(201, response.Code);
        DeviceDto device = response.As<DeviceDto>();
        DeviceId = device.Id;
        return device;
    }

    public async Task<ChallengeDto> RequestChallengeAsync()
    {
        ApiResponse response = await Client.PostAsync($"/api/devices/{DeviceId}/challenge");
        Assert.Equal(200, response.Code);
        return response.As<ChallengeDto>();
    }

    public byte[] Sign(ChallengeDto challenge, string qrToken)
        => _key.SignData(ScanMessage.Build(challenge.Nonce, qrToken, DeviceId), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    public async Task<ApiResponse> CheckInAsync(string qrToken)
    {
        ChallengeDto challenge = await RequestChallengeAsync();
        return await Client.PostAsync("/api/checkin", new CheckInRequest(qrToken, DeviceId, challenge.ChallengeId, Sign(challenge, qrToken)));
    }

    public void Dispose()
    {
        _key.Dispose();
        Client.Dispose();
    }
}

/// <summary>Convenience builders that go through the public API only, so every test also exercises the endpoints it depends on.</summary>
public static class Scenario
{
    private static int _counter;

    public static string Unique(string prefix) => $"{prefix}{Interlocked.Increment(ref _counter)}x{Guid.NewGuid().ToString("N")[..6]}";

    public static async Task<UserDto> CreateInstructorAsync(ApiClient admin, string? username = null, string[]? permissionCodes = null, string password = TestServer.DefaultPassword)
    {
        ApiResponse response = await admin.PostAsync("/api/users", new CreateUserRequest(UserType.Instructor, username ?? Unique("dr."), "Dr. Test Instructor",
            Unique("inst") + "@college.test", password, EmployeeId: Unique("E"), Title: InstructorTitle.Doctor, Department: "Computer Science", PermissionCodes: permissionCodes));
        Assert.Equal(201, response.Code);
        return response.As<UserDto>();
    }

    public static async Task<UserDto> CreateAdminAsync(ApiClient admin, string? username = null, string[]? permissionCodes = null, string password = TestServer.DefaultPassword)
    {
        ApiResponse response = await admin.PostAsync("/api/users", new CreateUserRequest(UserType.Admin, username ?? Unique("adm."), "Test Administrator",
            null, password, Office: "Office 1", PermissionCodes: permissionCodes));
        Assert.Equal(201, response.Code);
        return response.As<UserDto>();
    }

    public static async Task<ApiClient> SignInAsync(TestServer server, string username, string password = TestServer.DefaultPassword)
    {
        ApiClient client = server.NewClient();
        ApiResponse response = await client.LoginAsync(username, password);
        Assert.Equal(200, response.Code);
        return client;
    }

    public static async Task<RoomDto> CreateRoomAsync(ApiClient admin, string? code = null, RoomType type = RoomType.LectureHall, int defaultMinutes = 60, string building = "Main")
    {
        ApiResponse response = await admin.PostAsync("/api/rooms", new RoomRequest(type, code ?? Unique("R"), building, 1, 60, defaultMinutes,
            IsAmphitheater: false, LabType: type == RoomType.Lab ? "Networking" : null));
        Assert.Equal(201, response.Code);
        return response.As<RoomDto>();
    }

    /// <summary>An instructor with a signed-in browser and an approved device, ready to scan.</summary>
    public static async Task<TestPhone> CreateReadyPhoneAsync(TestServer server, ApiClient admin, string? username = null)
    {
        UserDto instructor = await CreateInstructorAsync(admin, username);
        TestPhone phone = new(await SignInAsync(server, instructor.Username), instructor);
        DeviceDto device = await phone.EnrollAsync();
        ApiResponse approval = await admin.PostAsync($"/api/devices/{device.Id}/approve");
        Assert.Equal(200, approval.Code);
        return phone;
    }
}
