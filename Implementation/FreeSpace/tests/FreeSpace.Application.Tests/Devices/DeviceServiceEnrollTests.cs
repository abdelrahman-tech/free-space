using FreeSpace.Application.Common;
using FreeSpace.Application.Devices;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Devices;

public sealed class DeviceServiceEnrollTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task EnrollDeviceAsync_ValidKey_CreatesAPendingDeviceOwnedByTheCaller()
    {
        Instructor owner = _world.AddInstructor();
        Device device = await _world.DeviceService.EnrollDeviceAsync(TestWorld.ActorFor(owner), KeyFactory.NewPublicKeyBase64(), "My Pixel", null, CancellationToken.None);
        Assert.Equal(DeviceStatus.Pending, device.Status);
        Assert.Equal(owner.Id, device.InstructorId);
        Assert.Equal("My Pixel", device.Label);
        Assert.False(device.AttestationVerified);
        Assert.Equal(TestWorld.Start, device.EnrolledAt);
        Assert.NotNull(await _world.Devices.FindByIdAsync(device.Id, CancellationToken.None));
    }

    [Fact] public async Task EnrollDeviceAsync_Administrator_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.EnrollDeviceAsync(_world.AdminActor, KeyFactory.NewPublicKeyBase64(), "x", null, CancellationToken.None));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("***not base64***")]
    [InlineData("AAAA")]
    public async Task EnrollDeviceAsync_InvalidPublicKey_IsRejectedBeforeAnythingIsStored(string? publicKey)
    {
        Actor actor = TestWorld.ActorFor(_world.AddInstructor());
        Assert.Equal("publicKey", await TestData.ValidationParameterAsync(() => _world.DeviceService.EnrollDeviceAsync(actor, publicKey!, "x", null, CancellationToken.None)));
        Assert.Empty(await _world.Devices.ListAsync(null, null, CancellationToken.None));
    }

    [Fact]
    public async Task EnrollDeviceAsync_SameKeyTwiceBySameInstructor_Conflicts()
    {
        Actor actor = TestWorld.ActorFor(_world.AddInstructor());
        string key = KeyFactory.NewPublicKeyBase64();
        await _world.DeviceService.EnrollDeviceAsync(actor, key, "a", null, CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() => _world.DeviceService.EnrollDeviceAsync(actor, key, "b", null, CancellationToken.None));
    }

    [Fact]
    public async Task EnrollDeviceAsync_KeyAlreadyEnrolledByAnotherInstructor_Conflicts()
    {
        string key = KeyFactory.NewPublicKeyBase64();
        await _world.DeviceService.EnrollDeviceAsync(TestWorld.ActorFor(_world.AddInstructor("dr.first")), key, "a", null, CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() => _world.DeviceService.EnrollDeviceAsync(TestWorld.ActorFor(_world.AddInstructor("dr.second")), key, "b", null, CancellationToken.None));
    }

}

public sealed class DeviceServiceEnrollInputTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task EnrollDeviceAsync_KeyWithSurroundingWhitespace_IsTheSameKey()
    {
        Actor actor = TestWorld.ActorFor(_world.AddInstructor());
        string key = KeyFactory.NewPublicKeyBase64();
        await _world.DeviceService.EnrollDeviceAsync(actor, key, "a", null, CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() => _world.DeviceService.EnrollDeviceAsync(actor, "  " + key + "\n", "b", null, CancellationToken.None));
    }

    [Fact] public async Task EnrollDeviceAsync_NullLabel_IsAllowed() => Assert.Null((await _world.DeviceService.EnrollDeviceAsync(TestWorld.ActorFor(_world.AddInstructor()), KeyFactory.NewPublicKeyBase64(), null, null, CancellationToken.None)).Label);
    [Fact] public async Task EnrollDeviceAsync_LabelOverTheLimit_IsRejected() => Assert.Equal("label", await TestData.ValidationParameterAsync(() => _world.DeviceService.EnrollDeviceAsync(TestWorld.ActorFor(_world.AddInstructor()), KeyFactory.NewPublicKeyBase64(), new string('L', Device.MaximumLabelLength + 1), null, CancellationToken.None)));
    [Fact] public async Task EnrollDeviceAsync_LabelOfExactlyTheMaximumLength_IsAccepted() => Assert.Equal(Device.MaximumLabelLength, (await _world.DeviceService.EnrollDeviceAsync(TestWorld.ActorFor(_world.AddInstructor()), KeyFactory.NewPublicKeyBase64(), new string('L', Device.MaximumLabelLength), null, CancellationToken.None)).Label!.Length);
    [Fact] public async Task EnrollDeviceAsync_BlankLabel_IsStoredAsNoLabel() => Assert.Null((await _world.DeviceService.EnrollDeviceAsync(TestWorld.ActorFor(_world.AddInstructor()), KeyFactory.NewPublicKeyBase64(), "   ", null, CancellationToken.None)).Label);
}

public sealed class DeviceServiceEnrollLimitTests
{
    private static Task<Device> EnrollAsync(TestWorld world, Actor actor, byte[]? evidence = null) => world.DeviceService.EnrollDeviceAsync(actor, KeyFactory.NewPublicKeyBase64(), "phone", evidence, CancellationToken.None);

    [Fact]
    public async Task EnrollDeviceAsync_SixthLiveDevice_Conflicts()
    {
        TestWorld world = new();
        Actor actor = TestWorld.ActorFor(world.AddInstructor());
        for (int index = 0; index < 5; index++) await EnrollAsync(world, actor);
        await Assert.ThrowsAsync<ConflictException>(() => EnrollAsync(world, actor));
    }

    [Fact]
    public async Task EnrollDeviceAsync_FifthLiveDevice_IsStillAllowed()
    {
        TestWorld world = new();
        Actor actor = TestWorld.ActorFor(world.AddInstructor());
        for (int index = 0; index < 4; index++) await EnrollAsync(world, actor);
        Assert.NotNull(await EnrollAsync(world, actor));
    }

    [Fact]
    public async Task EnrollDeviceAsync_RevokedDevicesDoNotCountTowardsTheLimit()
    {
        TestWorld world = new(deviceOptions: new DeviceOptions(2));
        Actor actor = TestWorld.ActorFor(world.AddInstructor());
        Device first = await EnrollAsync(world, actor);
        await EnrollAsync(world, actor);
        await world.DeviceService.RevokeDeviceAsync(actor, first.Id, CancellationToken.None);
        Assert.NotNull(await EnrollAsync(world, actor));
    }

    [Fact]
    public async Task EnrollDeviceAsync_TheLimitIsPerInstructor()
    {
        TestWorld world = new(deviceOptions: new DeviceOptions(1));
        await EnrollAsync(world, TestWorld.ActorFor(world.AddInstructor("dr.one")));
        Assert.NotNull(await EnrollAsync(world, TestWorld.ActorFor(world.AddInstructor("dr.two"))));
    }

    [Fact]
    public async Task EnrollDeviceAsync_ValidEvidenceAndAcceptingVerifier_MarksTheKeyAttested()
    {
        StubAttestationVerifier verifier = new(true);
        TestWorld world = new(verifier);
        Device device = await EnrollAsync(world, TestWorld.ActorFor(world.AddInstructor()), [1, 2, 3]);
        Assert.True(device.AttestationVerified);
        Assert.Equal(1, verifier.CallCount);
    }

    [Fact]
    public async Task EnrollDeviceAsync_EvidenceRejectedByTheVerifier_EnrolsUnattested()
    {
        TestWorld world = new(new StubAttestationVerifier(false));
        Assert.False((await EnrollAsync(world, TestWorld.ActorFor(world.AddInstructor()), [1, 2, 3])).AttestationVerified);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(new byte[0])]
    public async Task EnrollDeviceAsync_NoEvidence_NeverAsksTheVerifier(byte[]? evidence)
    {
        StubAttestationVerifier verifier = new(true);
        TestWorld world = new(verifier);
        Assert.False((await EnrollAsync(world, TestWorld.ActorFor(world.AddInstructor()), evidence)).AttestationVerified);
        Assert.Equal(0, verifier.CallCount);
    }

    [Fact]
    public async Task EnrollDeviceAsync_DuplicateKeyWithEvidence_DoesNotBotherTheVerifier()
    {
        StubAttestationVerifier verifier = new(true);
        TestWorld world = new(verifier);
        Actor actor = TestWorld.ActorFor(world.AddInstructor());
        string key = KeyFactory.NewPublicKeyBase64();
        await world.DeviceService.EnrollDeviceAsync(actor, key, "a", [1], CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() => world.DeviceService.EnrollDeviceAsync(actor, key, "b", [1], CancellationToken.None));
        Assert.Equal(1, verifier.CallCount);
    }
}
