using System.Security.Cryptography;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class DeviceTests
{
    private static readonly Guid InstructorId = Guid.CreateVersion7();

    private static Device Build(
        string? publicKey = null, string? fingerprint = null, string algorithm = Device.SupportedKeyAlgorithm,
        DeviceStatus status = DeviceStatus.Pending, DateTimeOffset? approvedAt = null, string? label = "Phone",
        Guid? id = null, Guid? instructorId = null)
    {
        string key = publicKey ?? TestData.NewPublicKeyBase64();
        return new Device(id ?? Guid.CreateVersion7(), instructorId ?? InstructorId, label, key, algorithm,
            fingerprint ?? Device.ComputeFingerprint(key), attestationVerified: false, status, TestData.Now, approvedAt);
    }

    private static string P384PublicKey()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    // ---- Enroll ----------------------------------------------------------------------------------------------------
    [Fact] public void Enroll_CreatesAPendingDevice() => Assert.Equal(DeviceStatus.Pending, TestData.NewPendingDevice(InstructorId).Status);
    [Fact] public void Enroll_HasNoApprovalTime() => Assert.Null(TestData.NewPendingDevice(InstructorId).ApprovedAt);
    [Fact] public void Enroll_TrimsTheLabel() => Assert.Equal("Pixel", TestData.NewPendingDevice(InstructorId, label: "  Pixel ").Label);
    [Fact] public void Enroll_BlankLabelBecomesNull() => Assert.Null(TestData.NewPendingDevice(InstructorId, label: "   ").Label);
    [Fact]
    public void Enroll_FingerprintIsLowerHexSha256OfTheDerKey()
    {
        string key = TestData.NewPublicKeyBase64();
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(key))).ToLowerInvariant(), TestData.NewPendingDevice(InstructorId, key).KeyFingerprint);
    }
    [Fact] public void Enroll_RecordsTheEnrollmentTimeAndOwner() { Device device = TestData.NewPendingDevice(InstructorId); Assert.Equal(TestData.Now, device.EnrolledAt); Assert.Equal(InstructorId, device.InstructorId); }
    [Fact] public void Enroll_RejectsAnInvalidKey() => Assert.Equal("publicKey", TestData.ValidationParameter(() => Device.Enroll(InstructorId, "x", "AAAA", false, TestData.Now)));
    [Fact] public void Enroll_RejectsAnEmptyInstructorId() => Assert.Equal("instructorId", TestData.ValidationParameter(() => Device.Enroll(Guid.Empty, "x", TestData.NewPublicKeyBase64(), false, TestData.Now)));
    [Fact] public void Enroll_GivesEachDeviceANewId() => Assert.NotEqual(TestData.NewPendingDevice(InstructorId).Id, TestData.NewPendingDevice(InstructorId).Id);
    [Fact] public void Enroll_StoresTheAttestationFlag() => Assert.True(Device.Enroll(InstructorId, null, TestData.NewPublicKeyBase64(), true, TestData.Now).AttestationVerified);

    // ---- ComputeFingerprint ----------------------------------------------------------------------------------------
    [Fact] public void ComputeFingerprint_Returns64LowerCaseHexCharacters() => Assert.True(System.Text.RegularExpressions.Regex.IsMatch(Device.ComputeFingerprint(TestData.NewPublicKeyBase64()), "^[0-9a-f]{64}$"));
    [Fact] public void ComputeFingerprint_IsDeterministic() { string key = TestData.NewPublicKeyBase64(); Assert.Equal(Device.ComputeFingerprint(key), Device.ComputeFingerprint(key)); }
    [Fact] public void ComputeFingerprint_DiffersBetweenKeys() => Assert.NotEqual(Device.ComputeFingerprint(TestData.NewPublicKeyBase64()), Device.ComputeFingerprint(TestData.NewPublicKeyBase64()));
    [Fact] public void ComputeFingerprint_IgnoresSurroundingWhitespace() { string key = TestData.NewPublicKeyBase64(); Assert.Equal(Device.ComputeFingerprint(key), Device.ComputeFingerprint("  " + key + "\n")); }
    [Fact] public void ComputeFingerprint_RejectsAKeyOnAnotherCurve() => Assert.Equal("publicKey", TestData.ValidationParameter(() => Device.ComputeFingerprint(P384PublicKey())));
    [Fact] public void ComputeFingerprint_RejectsTrailingBytesAfterTheKey()
    {
        byte[] der = Convert.FromBase64String(TestData.NewPublicKeyBase64());
        Assert.Equal("publicKey", TestData.ValidationParameter(() => Device.ComputeFingerprint(Convert.ToBase64String([.. der, 0x00]))));
    }
    [Fact] public void ComputeFingerprint_RejectsEmptyKey() => Assert.Equal("publicKey", TestData.ValidationParameter(() => Device.ComputeFingerprint("")));
    [Fact] public void ComputeFingerprint_RejectsNonBase64Text() => Assert.Equal("publicKey", TestData.ValidationParameter(() => Device.ComputeFingerprint("not base64!!")));
    [Fact] public void ComputeFingerprint_RejectsAnRsaKeyEvenIfItIsValidSpki()
    {
        using RSA rsa = RSA.Create(1024);
        Assert.Equal("publicKey", TestData.ValidationParameter(() => Device.ComputeFingerprint(Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()))));
    }
    [Fact] public void ComputeFingerprint_RejectsOverlongInputBeforeParsingIt() => Assert.Equal("publicKey", TestData.ValidationParameter(() => Device.ComputeFingerprint(TestData.Repeat('A', Device.MaximumPublicKeyLength + 4))));

    // ---- Approve ---------------------------------------------------------------------------------------------------
    [Fact] public void Approve_MovesPendingToApproved() { Device device = Build(); device.Approve(TestData.Now); Assert.Equal(DeviceStatus.Approved, device.Status); }
    [Fact] public void Approve_RecordsTheApprovalTime() { Device device = Build(); device.Approve(TestData.Now.AddHours(1)); Assert.Equal(TestData.Now.AddHours(1), device.ApprovedAt); }
    [Fact] public void Approve_IsIdempotentAndKeepsTheFirstApprovalTime()
    {
        Device device = Build();
        device.Approve(TestData.Now);
        device.Approve(TestData.Now.AddDays(1));
        Assert.Equal(TestData.Now, device.ApprovedAt);
    }
    [Fact] public void Approve_RejectsARevokedDevice() => Assert.Throws<InvalidStateException>(() => { Device device = Build(); device.Revoke(); device.Approve(TestData.Now); });
    [Fact] public void Approve_FailureLeavesTheDeviceRevoked() { Device device = Build(); device.Revoke(); try { device.Approve(TestData.Now); } catch (InvalidStateException) { } Assert.Equal(DeviceStatus.Revoked, device.Status); }
    [Fact] public void Approve_MakesTheDeviceUsable() { Device device = Build(); device.Approve(TestData.Now); Assert.True(device.IsUsable()); }
    [Fact] public void Approve_AcceptsTheMinimumTimestamp() { Device device = Build(); device.Approve(DateTimeOffset.MinValue); Assert.Equal(DateTimeOffset.MinValue, device.ApprovedAt); }

    // ---- Revoke ----------------------------------------------------------------------------------------------------
    [Fact] public void Revoke_MovesApprovedToRevoked() { Device device = Build(); device.Approve(TestData.Now); device.Revoke(); Assert.Equal(DeviceStatus.Revoked, device.Status); }
    [Fact] public void Revoke_WorksOnAPendingDevice() { Device device = Build(); device.Revoke(); Assert.Equal(DeviceStatus.Revoked, device.Status); }
    [Fact] public void Revoke_IsIdempotent() { Device device = Build(); device.Revoke(); device.Revoke(); Assert.Equal(DeviceStatus.Revoked, device.Status); }
    [Fact] public void Revoke_KeepsTheApprovalTimeForAudit() { Device device = Build(); device.Approve(TestData.Now); device.Revoke(); Assert.Equal(TestData.Now, device.ApprovedAt); }
    [Fact] public void Revoke_MakesTheDeviceUnusable() { Device device = Build(); device.Approve(TestData.Now); device.Revoke(); Assert.False(device.IsUsable()); }

    // ---- IsUsable --------------------------------------------------------------------------------------------------
    [Fact] public void IsUsable_IsFalseForPending() => Assert.False(Build().IsUsable());
    [Fact] public void IsUsable_IsTrueForApproved() => Assert.True(Build(status: DeviceStatus.Approved, approvedAt: TestData.Now).IsUsable());
    [Fact] public void IsUsable_IsFalseForRevoked() => Assert.False(Build(status: DeviceStatus.Revoked).IsUsable());
    [Fact] public void IsUsable_IsFalseForFreshlyEnrolled() => Assert.False(TestData.NewPendingDevice(InstructorId).IsUsable());
    [Fact] public void IsUsable_FollowsTheLifecycle() { Device device = Build(); Assert.False(device.IsUsable()); device.Approve(TestData.Now); Assert.True(device.IsUsable()); device.Revoke(); Assert.False(device.IsUsable()); }

    // ---- VerifySignature -------------------------------------------------------------------------------------------
    private static (Device Device, ECDsa Key) DeviceWithKey()
    {
        (ECDsa key, string publicKey) = TestData.NewKeyPair();
        return (Build(publicKey), key);
    }
    private static byte[] Sign(ECDsa key, byte[] data) => key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    [Fact] public void VerifySignature_AcceptsAValidSignature() { (Device device, ECDsa key) = DeviceWithKey(); byte[] data = [1, 2, 3]; Assert.True(device.VerifySignature(data, Sign(key, data))); }
    [Fact] public void VerifySignature_RejectsTamperedData() { (Device device, ECDsa key) = DeviceWithKey(); byte[] signature = Sign(key, [1, 2, 3]); Assert.False(device.VerifySignature([1, 2, 4], signature)); }
    [Fact] public void VerifySignature_RejectsATamperedSignature() { (Device device, ECDsa key) = DeviceWithKey(); byte[] data = [1, 2, 3]; byte[] signature = Sign(key, data); signature[10] ^= 0x01; Assert.False(device.VerifySignature(data, signature)); }
    [Fact] public void VerifySignature_RejectsASignatureFromAnotherKey() { (Device device, _) = DeviceWithKey(); (_, ECDsa otherKey) = DeviceWithKey(); byte[] data = [9]; Assert.False(device.VerifySignature(data, Sign(otherKey, data))); }
    [Fact] public void VerifySignature_RejectsNullData_OrANullSignature() { (Device device, _) = DeviceWithKey(); Assert.False(device.VerifySignature(null, new byte[64])); Assert.False(device.VerifySignature([1], null)); }
    [Theory]
    [InlineData(0)]
    [InlineData(63)]
    [InlineData(65)]
    public void VerifySignature_RejectsWrongSignatureLengths(int length) { (Device device, _) = DeviceWithKey(); Assert.False(device.VerifySignature([1], new byte[length])); }
    [Fact] public void VerifySignature_RejectsDerEncodedSignatures() { (Device device, ECDsa key) = DeviceWithKey(); byte[] data = [1, 2]; Assert.False(device.VerifySignature(data, key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))); }
    [Fact] public void VerifySignature_AcceptsAnEmptyMessageWhenProperlySigned() { (Device device, ECDsa key) = DeviceWithKey(); Assert.True(device.VerifySignature([], Sign(key, []))); }

    // ---- Constructor -----------------------------------------------------------------------------------------------
    [Fact] public void Constructor_RejectsAnotherKeyAlgorithm() => Assert.Equal("keyAlgorithm", TestData.ValidationParameter(() => Build(algorithm: "RSA")));
    [Fact] public void Constructor_RejectsAMismatchedFingerprint() => Assert.Equal("keyFingerprint", TestData.ValidationParameter(() => Build(fingerprint: TestData.Repeat('a', 64))));
    [Fact] public void Constructor_RejectsAnUpperCaseFingerprint() { string key = TestData.NewPublicKeyBase64(); Assert.Equal("keyFingerprint", TestData.ValidationParameter(() => Build(key, Device.ComputeFingerprint(key).ToUpperInvariant()))); }
    [Fact] public void Constructor_RejectsApprovedWithoutApprovalTime() => Assert.Equal("approvedAt", TestData.ValidationParameter(() => Build(status: DeviceStatus.Approved)));
    [Fact] public void Constructor_RejectsPendingWithApprovalTime() => Assert.Equal("approvedAt", TestData.ValidationParameter(() => Build(status: DeviceStatus.Pending, approvedAt: TestData.Now)));
    [Fact] public void Constructor_AcceptsRevokedWithoutApprovalTime() => Assert.Equal(DeviceStatus.Revoked, Build(status: DeviceStatus.Revoked).Status);
    [Fact] public void Constructor_AcceptsRevokedWithApprovalTime() => Assert.Equal(TestData.Now, Build(status: DeviceStatus.Revoked, approvedAt: TestData.Now).ApprovedAt);
    [Fact] public void Constructor_RejectsAnUndefinedStatus() => Assert.Equal("status", TestData.ValidationParameter(() => Build(status: (DeviceStatus)99)));
    [Fact] public void Constructor_RejectsAnEmptyId() => Assert.Equal("id", TestData.ValidationParameter(() => Build(id: Guid.Empty)));
    [Fact] public void Constructor_RejectsALabelOver100Characters() => Assert.Equal("label", TestData.ValidationParameter(() => Build(label: TestData.Repeat('l', 101))));
}

public sealed class DeviceStatusEnumTests
{
    [Theory]
    [InlineData(DeviceStatus.Pending, 1)]
    [InlineData(DeviceStatus.Approved, 2)]
    [InlineData(DeviceStatus.Revoked, 3)]
    public void DeviceStatusEnum_ValuesMatchTheDatabaseMapping(DeviceStatus status, int expected) => Assert.Equal(expected, (int)status);
    [Fact] public void DeviceStatusEnum_ZeroIsUndefined() => Assert.False(Enum.IsDefined((DeviceStatus)0));
    [Fact] public void DeviceStatusEnum_FourIsUndefined() => Assert.False(Enum.IsDefined((DeviceStatus)4));
}
