using System.Security.Cryptography;
using FreeSpace.Domain.Devices;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class DeviceEnrollTests : ServerTestBase
{
    private static string NewKey()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public async Task Enroll_Instructor_Returns201AsPendingWithAFingerprintAndNoKeyMaterial()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto user) = await NewInstructorSessionAsync(admin);
        string key = NewKey();
        ApiResponse response = await instructor.PostAsync("/api/devices", new EnrollDeviceRequest(key, "My phone"));
        Assert.Equal(201, response.Code);
        DeviceDto device = response.As<DeviceDto>();
        Assert.Equal(DeviceStatus.Pending, device.Status);
        Assert.Equal(user.Id, device.InstructorId);
        Assert.Equal(64, device.KeyFingerprint.Length);
        Assert.False(response.Body.Contains(key));
    }

    [Fact]
    public async Task Enroll_SameKeyTwice_Returns409()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        string key = NewKey();
        await instructor.PostAsync("/api/devices", new EnrollDeviceRequest(key, "One"));
        Assert.Equal(409, (await instructor.PostAsync("/api/devices", new EnrollDeviceRequest(key, "Two"))).Code);
    }

    [Fact]
    public async Task Enroll_SameKeyByAnotherInstructor_Returns409()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient first, _) = await NewInstructorSessionAsync(admin);
        (ApiClient second, _) = await NewInstructorSessionAsync(admin);
        string key = NewKey();
        await first.PostAsync("/api/devices", new EnrollDeviceRequest(key, "Mine"));
        Assert.Equal(409, (await second.PostAsync("/api/devices", new EnrollDeviceRequest(key, "Stolen"))).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("%%%not-base64%%%")]
    [InlineData("AAAA")]
    public async Task Enroll_UnusableKey_Returns400NamingThePublicKeyField(string key)
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        ApiResponse response = await instructor.PostAsync("/api/devices", new EnrollDeviceRequest(key, "Bad"));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty("publicKey", out _));
    }

    [Fact]
    public async Task Enroll_KeyOnAnotherCurve_Returns400()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        using ECDsa p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Equal(400, (await instructor.PostAsync("/api/devices", new EnrollDeviceRequest(Convert.ToBase64String(p384.ExportSubjectPublicKeyInfo()), "P-384"))).Code);
    }

    [Fact]
    public async Task Enroll_AsAnAdministrator_Returns403()
        => Assert.Equal(403, (await (await AdminAsync()).PostAsync("/api/devices", new EnrollDeviceRequest(NewKey(), "Admin phone"))).Code);

    [Fact]
    public async Task Enroll_SixthLiveDevice_Returns409ButRevokedOnesDoNotCount()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Guid first = Guid.Empty;
        for (int index = 0; index < 5; index++)
        {
            DeviceDto device = (await instructor.PostAsync("/api/devices", new EnrollDeviceRequest(NewKey(), "D" + index))).As<DeviceDto>();
            if (index == 0) first = device.Id;
        }
        Assert.Equal(409, (await instructor.PostAsync("/api/devices", new EnrollDeviceRequest(NewKey(), "D6"))).Code);
        Assert.Equal(200, (await instructor.PostAsync($"/api/devices/{first}/revoke")).Code);
        Assert.Equal(201, (await instructor.PostAsync("/api/devices", new EnrollDeviceRequest(NewKey(), "D6"))).Code);
    }

    [Fact]
    public async Task Enroll_WithoutASession_Returns401()
        => Assert.Equal(401, (await Anonymous().PostAsync("/api/devices", new EnrollDeviceRequest(NewKey(), "x"))).Code);
}

public sealed class DeviceApprovalTests : ServerTestBase
{
    [Fact]
    public async Task Approve_Admin_MovesAPendingDeviceToApproved()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = Track(new TestPhone(await SignedInAsync((await Scenario.CreateInstructorAsync(admin)).Username), null!));
        DeviceDto pending = await phone.EnrollAsync();
        DeviceDto approved = (await admin.PostAsync($"/api/devices/{pending.Id}/approve")).As<DeviceDto>();
        Assert.Equal(DeviceStatus.Approved, approved.Status);
        Assert.NotNull(approved.ApprovedAt);
    }

    [Fact]
    public async Task Approve_IsIdempotent()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        Assert.Equal(200, (await admin.PostAsync($"/api/devices/{phone.DeviceId}/approve")).Code);
    }

    [Fact]
    public async Task Approve_ARevokedDevice_Returns409()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        await admin.PostAsync($"/api/devices/{phone.DeviceId}/revoke");
        Assert.Equal(409, (await admin.PostAsync($"/api/devices/{phone.DeviceId}/approve")).Code);
    }

    [Fact]
    public async Task Approve_AsTheOwningInstructor_Returns403()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        TestPhone phone = Track(new TestPhone(await SignedInAsync(user.Username), user));
        DeviceDto pending = await phone.EnrollAsync();
        Assert.Equal(403, (await phone.Client.PostAsync($"/api/devices/{pending.Id}/approve")).Code);
    }

    [Fact] public async Task Approve_UnknownDevice_Returns404() => Assert.Equal(404, (await (await AdminAsync()).PostAsync($"/api/devices/{Guid.CreateVersion7()}/approve")).Code);

    [Fact]
    public async Task Revoke_OwnerMayRevokeTheirOwnDevice()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        DeviceDto revoked = (await phone.Client.PostAsync($"/api/devices/{phone.DeviceId}/revoke")).As<DeviceDto>();
        Assert.Equal(DeviceStatus.Revoked, revoked.Status);
    }

    [Fact]
    public async Task Revoke_AnotherInstructorsDevice_Returns404WithoutRevealingIt()
    {
        ApiClient admin = await AdminAsync();
        TestPhone owner = await ReadyPhoneAsync(admin);
        (ApiClient other, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(404, (await other.PostAsync($"/api/devices/{owner.DeviceId}/revoke")).Code);
        Assert.Equal(DeviceStatus.Approved, (await admin.GetAsync("/api/devices")).As<DeviceDto[]>().Single().Status);
    }

    [Fact]
    public async Task Revoke_AdminMayRevokeAnyDevice()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        Assert.Equal(DeviceStatus.Revoked, (await admin.PostAsync($"/api/devices/{phone.DeviceId}/revoke")).As<DeviceDto>().Status);
    }

    [Fact]
    public async Task Revoke_UnknownDevice_Returns404() => Assert.Equal(404, (await (await AdminAsync()).PostAsync($"/api/devices/{Guid.CreateVersion7()}/revoke")).Code);

    [Fact]
    public async Task Revoke_AlreadyRevokedDevice_IsIdempotent()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        await admin.PostAsync($"/api/devices/{phone.DeviceId}/revoke");
        ApiResponse again = await admin.PostAsync($"/api/devices/{phone.DeviceId}/revoke");
        Assert.Equal(200, again.Code);
        Assert.Equal(DeviceStatus.Revoked, again.As<DeviceDto>().Status);
    }

    [Fact]
    public async Task Revoke_ARevokedDevicesChallengeRequestIsRefused()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        await admin.PostAsync($"/api/devices/{phone.DeviceId}/revoke");
        Assert.Equal(403, (await phone.Client.PostAsync($"/api/devices/{phone.DeviceId}/challenge")).Code);
    }
}

public sealed class DeviceListTests : ServerTestBase
{
    [Fact]
    public async Task List_Mine_ShowsOnlyTheCallersDevices()
    {
        ApiClient admin = await AdminAsync();
        TestPhone first = await ReadyPhoneAsync(admin);
        await ReadyPhoneAsync(admin);
        DeviceDto only = Assert.Single((await first.Client.GetAsync("/api/devices/mine")).As<DeviceDto[]>());
        Assert.Equal(first.DeviceId, only.Id);
    }

    [Fact]
    public async Task List_Admin_SeesEveryDevice()
    {
        ApiClient admin = await AdminAsync();
        await ReadyPhoneAsync(admin);
        await ReadyPhoneAsync(admin);
        Assert.Equal(2, (await admin.GetAsync("/api/devices")).Json.GetArrayLength());
    }

    [Fact]
    public async Task List_FilteredByStatus_ReturnsOnlyThatStatus()
    {
        ApiClient admin = await AdminAsync();
        TestPhone approved = await ReadyPhoneAsync(admin);
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        TestPhone pending = Track(new TestPhone(await SignedInAsync(user.Username), user));
        await pending.EnrollAsync();
        DeviceDto only = Assert.Single((await admin.GetAsync("/api/devices?status=pending")).As<DeviceDto[]>());
        Assert.Equal(pending.DeviceId, only.Id);
        Assert.NotEqual(approved.DeviceId, only.Id);
    }

    [Theory]
    [InlineData("7")]
    [InlineData("banana")]
    [InlineData("1")]
    public async Task List_UnknownOrNumericStatus_Returns400(string status)
        => Assert.Equal(400, (await (await AdminAsync()).GetAsync("/api/devices?status=" + status)).Code);

    [Fact]
    public async Task List_AsAnInstructor_Returns403()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.GetAsync("/api/devices")).Code);
    }

    [Fact]
    public async Task List_FilteredByInstructor_ReturnsThatInstructorsDevices()
    {
        ApiClient admin = await AdminAsync();
        TestPhone first = await ReadyPhoneAsync(admin);
        await ReadyPhoneAsync(admin);
        DeviceDto only = Assert.Single((await admin.GetAsync($"/api/devices?instructorId={first.Instructor.Id}")).As<DeviceDto[]>());
        Assert.Equal(first.DeviceId, only.Id);
    }
}

public sealed class DeviceChallengeTests : ServerTestBase
{
    [Fact]
    public async Task Challenge_ApprovedDevice_ReturnsA32ByteNonceThatExpiresInAboutAMinute()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto challenge = await phone.RequestChallengeAsync();
        Assert.Equal(32, challenge.Nonce.Length);
        Assert.Equal(TimeSpan.FromSeconds(60), challenge.ExpiresAt - challenge.IssuedAt);
        Assert.Equal(phone.DeviceId, challenge.DeviceId);
    }

    [Fact]
    public async Task Challenge_EachRequestGetsAFreshNonce()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        ChallengeDto first = await phone.RequestChallengeAsync();
        ChallengeDto second = await phone.RequestChallengeAsync();
        Assert.NotEqual(first.ChallengeId, second.ChallengeId);
        Assert.False(first.Nonce.SequenceEqual(second.Nonce));
    }

    [Fact]
    public async Task Challenge_PendingDevice_Returns403()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        TestPhone phone = Track(new TestPhone(await SignedInAsync(user.Username), user));
        await phone.EnrollAsync();
        Assert.Equal(403, (await phone.Client.PostAsync($"/api/devices/{phone.DeviceId}/challenge")).Code);
    }

    [Fact]
    public async Task Challenge_SomeoneElsesDevice_Returns404()
    {
        ApiClient admin = await AdminAsync();
        TestPhone owner = await ReadyPhoneAsync(admin);
        (ApiClient other, _) = await NewInstructorSessionAsync(admin);
        Assert.Equal(404, (await other.PostAsync($"/api/devices/{owner.DeviceId}/challenge")).Code);
    }

    [Fact]
    public async Task Challenge_AsAnAdministrator_Returns403()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        Assert.Equal(403, (await admin.PostAsync($"/api/devices/{phone.DeviceId}/challenge")).Code);
    }

    [Fact] public async Task Challenge_UnknownDevice_Returns404() { ApiClient admin = await AdminAsync(); (ApiClient instructor, _) = await NewInstructorSessionAsync(admin); Assert.Equal(404, (await instructor.PostAsync($"/api/devices/{Guid.CreateVersion7()}/challenge")).Code); }

    [Fact]
    public async Task Challenge_WithoutCheckInPermission_Returns403()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin, permissionCodes: [FreeSpace.Domain.Users.PermissionCodes.ViewRooms]);
        TestPhone phone = Track(new TestPhone(await SignedInAsync(user.Username), user));
        DeviceDto device = await phone.EnrollAsync();
        await admin.PostAsync($"/api/devices/{device.Id}/approve");
        Assert.Equal(403, (await phone.Client.PostAsync($"/api/devices/{device.Id}/challenge")).Code);
    }
}
