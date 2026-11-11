using System.Security.Cryptography;
using FreeSpace.Application.Common;
using FreeSpace.Application.Devices;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Devices;

public sealed class DeviceServiceChallengeTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task IssueChallengeAsync_ApprovedDevice_ReturnsAFreshSingleUseNonceValidForSixtySeconds()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        Assert.Equal(phone.Device.Id, challenge.DeviceId);
        Assert.Equal(ScanChallenge.GeneratedNonceLength, challenge.Nonce.Length);
        Assert.Equal(TestWorld.Start, challenge.IssuedAt);
        Assert.Equal(TestWorld.Start + TimeSpan.FromSeconds(60), challenge.ExpiresAt);
        Assert.False(challenge.Consumed);
        Assert.NotNull(await _world.Challenges.FindByIdAsync(challenge.Id, CancellationToken.None));
    }

    [Fact] public async Task IssueChallengeAsync_PendingDevice_IsForbidden() { Phone phone = _world.AddPhone(approved: false); await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None)); Assert.Equal(0, _world.Challenges.Count); }
    [Fact] public async Task IssueChallengeAsync_RevokedDevice_IsForbidden() { Phone phone = _world.AddDeviceFor(_world.AddInstructor(), revoked: true); await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None)); }
    [Fact] public async Task IssueChallengeAsync_SomeoneElsesDevice_LooksLikeAMissingDevice() { Phone owner = _world.AddPhone("dr.owner"); Phone other = _world.AddPhone("dr.other"); await Assert.ThrowsAsync<NotFoundException>(() => _world.DeviceService.IssueChallengeAsync(other.Actor, owner.Device.Id, CancellationToken.None)); }
    [Fact] public async Task IssueChallengeAsync_UnknownDevice_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.DeviceService.IssueChallengeAsync(TestWorld.ActorFor(_world.AddInstructor()), Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task IssueChallengeAsync_Administrator_IsForbiddenBeforeAnyLookup() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.IssueChallengeAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task IssueChallengeAsync_InstructorWithoutCheckIn_IsForbidden() { Phone phone = _world.AddPhone("dr.viewer", true, PermissionCodes.ViewRooms); await Assert.ThrowsAsync<ForbiddenException>(() => _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None)); }

    [Fact]
    public async Task IssueChallengeAsync_ManyChallenges_NeverRepeatAnIdOrANonce()
    {
        Phone phone = _world.AddPhone();
        List<ScanChallenge> challenges = [];
        for (int index = 0; index < 50; index++) challenges.Add(await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None));
        Assert.Equal(50, challenges.Select(challenge => challenge.Id).Distinct().Count());
        Assert.Equal(50, challenges.Select(challenge => Convert.ToHexString(challenge.Nonce.Span)).Distinct().Count());
    }

    [Fact]
    public async Task IssueChallengeAsync_CustomLifetime_IsHonoured()
    {
        TestWorld world = new(deviceOptions: new DeviceOptions(5, TimeSpan.FromSeconds(7)));
        Phone phone = world.AddPhone();
        ScanChallenge challenge = await world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(7), challenge.ExpiresAt - challenge.IssuedAt);
    }
}

public sealed class DeviceServiceVerifyScanTests
{
    private const string QrToken = "qr-token-for-hall-a101";
    private readonly TestWorld _world = new();

    private Task<bool> VerifyAsync(Phone phone, ScanChallenge challenge, string? token, byte[]? signature)
        => _world.DeviceService.VerifyScanAsync(phone.Actor, phone.Device.Id, challenge.Id, token, signature, CancellationToken.None);

    private Task<ScanChallenge> IssueAsync(Phone phone) => _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);

    [Fact]
    public async Task VerifyScanAsync_CorrectSignature_IsAccepted()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        Assert.True(await VerifyAsync(phone, challenge, QrToken, TestWorld.Sign(phone, challenge, QrToken)));
    }

    [Fact]
    public async Task VerifyScanAsync_SignatureForADifferentQrToken_IsRejected()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        Assert.False(await VerifyAsync(phone, challenge, "qr-token-for-another-room", TestWorld.Sign(phone, challenge, QrToken)));
    }

    [Fact]
    public async Task VerifyScanAsync_SignatureFromAnotherKey_IsRejected()
    {
        Phone phone = _world.AddPhone();
        Phone thief = _world.AddPhone("dr.thief");
        ScanChallenge challenge = await IssueAsync(phone);
        Assert.False(await VerifyAsync(phone, challenge, QrToken, TestWorld.Sign(thief, challenge, QrToken)));
    }

    [Fact]
    public async Task VerifyScanAsync_OneFlippedSignatureBit_IsRejected()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        byte[] signature = TestWorld.Sign(phone, challenge, QrToken);
        signature[10] ^= 0x01;
        Assert.False(await VerifyAsync(phone, challenge, QrToken, signature));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(63)]
    [InlineData(65)]
    public async Task VerifyScanAsync_MalformedSignatureLength_IsRejectedWithoutThrowing(int length)
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        byte[]? signature = length < 0 ? null : new byte[length];
        Assert.False(await VerifyAsync(phone, challenge, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_ReplayingAnAcceptedScan_IsRejected()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        byte[] signature = TestWorld.Sign(phone, challenge, QrToken);
        Assert.True(await VerifyAsync(phone, challenge, QrToken, signature));
        Assert.False(await VerifyAsync(phone, challenge, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_AFailedAttemptBurnsTheChallenge_SoTheCorrectSignatureCannotBeTriedNext()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        Assert.False(await VerifyAsync(phone, challenge, QrToken, new byte[64]));
        Assert.False(await VerifyAsync(phone, challenge, QrToken, TestWorld.Sign(phone, challenge, QrToken)));
    }

}

public sealed class DeviceServiceVerifyScanBindingTests
{
    private const string QrToken = "qr-token-for-hall-a101";
    private readonly TestWorld _world = new();

    private Task<bool> VerifyAsync(Phone phone, ScanChallenge challenge, string token, byte[] signature)
        => _world.DeviceService.VerifyScanAsync(phone.Actor, phone.Device.Id, challenge.Id, token, signature, CancellationToken.None);

    private Task<ScanChallenge> IssueAsync(Phone phone) => _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);

    [Fact]
    public async Task VerifyScanAsync_SignatureOverAnotherDeviceId_IsRejected()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        byte[] foreignMessage = ScanMessage.Build(challenge.Nonce.Span, QrToken, Guid.CreateVersion7());
        byte[] signature = phone.Key.SignData(foreignMessage, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Assert.False(await VerifyAsync(phone, challenge, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_SignatureOverAnotherChallengeNonce_IsRejected()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge first = await IssueAsync(phone);
        ScanChallenge second = await IssueAsync(phone);
        Assert.False(await VerifyAsync(phone, second, QrToken, TestWorld.Sign(phone, first, QrToken)));
    }

    [Fact]
    public async Task VerifyScanAsync_TwoIndependentChallenges_CanBothBeUsedOnce()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge first = await IssueAsync(phone);
        ScanChallenge second = await IssueAsync(phone);
        Assert.True(await VerifyAsync(phone, first, QrToken, TestWorld.Sign(phone, first, QrToken)));
        Assert.True(await VerifyAsync(phone, second, QrToken, TestWorld.Sign(phone, second, QrToken)));
    }
    [Fact]
    public async Task VerifyScanAsync_SignatureOverAPrefixOfTheToken_IsRejected()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        Assert.False(await VerifyAsync(phone, challenge, QrToken, TestWorld.Sign(phone, challenge, QrToken[..^1])));
    }

    [Fact]
    public async Task VerifyScanAsync_DerEncodedSignature_IsRejectedBecauseTheProtocolIsFixedWidthP1363()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await IssueAsync(phone);
        byte[] der = phone.Key.SignData(ScanMessage.Build(challenge.Nonce.Span, QrToken, phone.Device.Id), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        Assert.False(await VerifyAsync(phone, challenge, QrToken, der));
    }
}

public sealed class DeviceServiceVerifyScanGuardTests
{
    private const string QrToken = "qr-token-for-hall-a101";
    private readonly TestWorld _world = new();

    private Task<bool> VerifyAsync(Actor actor, Guid deviceId, Guid challengeId, string? token, byte[]? signature)
        => _world.DeviceService.VerifyScanAsync(actor, deviceId, challengeId, token, signature, CancellationToken.None);

    private async Task<(Phone Phone, ScanChallenge Challenge, byte[] Signature)> ReadyAsync()
    {
        Phone phone = _world.AddPhone();
        ScanChallenge challenge = await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        return (phone, challenge, TestWorld.Sign(phone, challenge, QrToken));
    }

    [Fact]
    public async Task VerifyScanAsync_AtTheExactExpiryInstant_IsStillAccepted()
    {
        (Phone phone, ScanChallenge challenge, byte[] signature) = await ReadyAsync();
        _world.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.True(await VerifyAsync(phone.Actor, phone.Device.Id, challenge.Id, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_OneMillisecondAfterExpiry_IsRejected()
    {
        (Phone phone, ScanChallenge challenge, byte[] signature) = await ReadyAsync();
        _world.Clock.Advance(TimeSpan.FromSeconds(60) + TimeSpan.FromMilliseconds(1));
        Assert.False(await VerifyAsync(phone.Actor, phone.Device.Id, challenge.Id, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_ChallengeIssuedForAnotherDevice_IsRejectedWithoutBurningIt()
    {
        (Phone phone, ScanChallenge challenge, byte[] signature) = await ReadyAsync();
        Phone second = _world.AddDeviceFor(phone.Owner);
        Assert.False(await VerifyAsync(phone.Actor, second.Device.Id, challenge.Id, QrToken, signature));
        Assert.True(await VerifyAsync(phone.Actor, phone.Device.Id, challenge.Id, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_AnotherInstructorsActor_IsRejected()
    {
        (Phone phone, ScanChallenge challenge, byte[] signature) = await ReadyAsync();
        Actor stranger = TestWorld.ActorFor(_world.AddInstructor("dr.stranger"));
        Assert.False(await VerifyAsync(stranger, phone.Device.Id, challenge.Id, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_AdministratorActor_IsRejected()
    {
        (Phone phone, ScanChallenge challenge, byte[] signature) = await ReadyAsync();
        Assert.False(await VerifyAsync(_world.AdminActor, phone.Device.Id, challenge.Id, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_DeviceRevokedAfterTheChallengeWasIssued_IsRejected()
    {
        (Phone phone, ScanChallenge challenge, byte[] signature) = await ReadyAsync();
        await _world.DeviceService.RevokeDeviceAsync(phone.Actor, phone.Device.Id, CancellationToken.None);
        Assert.False(await VerifyAsync(phone.Actor, phone.Device.Id, challenge.Id, QrToken, signature));
    }

    [Fact]
    public async Task VerifyScanAsync_UnknownDeviceOrUnknownChallenge_IsRejected()
    {
        (Phone phone, ScanChallenge challenge, byte[] signature) = await ReadyAsync();
        Assert.False(await VerifyAsync(phone.Actor, Guid.CreateVersion7(), challenge.Id, QrToken, signature));
        Assert.False(await VerifyAsync(phone.Actor, phone.Device.Id, Guid.CreateVersion7(), QrToken, signature));
    }
}

public sealed class DeviceServiceVerifyScanTokenTests
{
    private readonly TestWorld _world = new();

    private async Task<(Phone Phone, ScanChallenge Challenge)> ReadyAsync()
    {
        Phone phone = _world.AddPhone();
        return (phone, await _world.DeviceService.IssueChallengeAsync(phone.Actor, phone.Device.Id, CancellationToken.None));
    }

    private async Task<bool> VerifyAsync(Phone phone, ScanChallenge challenge, string? token, byte[]? signature)
        => await _world.DeviceService.VerifyScanAsync(phone.Actor, phone.Device.Id, challenge.Id, token, signature, CancellationToken.None);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task VerifyScanAsync_BlankQrToken_IsRejectedAndTheChallengeIsStillBurned(string? token)
    {
        (Phone phone, ScanChallenge challenge) = await ReadyAsync();
        Assert.False(await VerifyAsync(phone, challenge, token, new byte[64]));
        Assert.False(await VerifyAsync(phone, challenge, "valid-token", TestWorld.Sign(phone, challenge, "valid-token")));
    }

    [Fact]
    public async Task VerifyScanAsync_QrTokenLongerThanTheProtocolMaximum_IsRejectedWithoutThrowing()
    {
        (Phone phone, ScanChallenge challenge) = await ReadyAsync();
        Assert.False(await VerifyAsync(phone, challenge, new string('t', ScanMessage.MaximumTokenLength + 1), new byte[64]));
    }

    [Fact]
    public async Task VerifyScanAsync_QrTokenOfExactlyTheMaximumLength_IsAcceptedWhenCorrectlySigned()
    {
        (Phone phone, ScanChallenge challenge) = await ReadyAsync();
        string token = new('t', ScanMessage.MaximumTokenLength);
        Assert.True(await VerifyAsync(phone, challenge, token, TestWorld.Sign(phone, challenge, token)));
    }

    [Fact]
    public async Task VerifyScanAsync_NonAsciiQrToken_IsSignedOverItsUtf8Bytes()
    {
        (Phone phone, ScanChallenge challenge) = await ReadyAsync();
        const string token = "قاعة-٧٠١-é";
        Assert.True(await VerifyAsync(phone, challenge, token, TestWorld.Sign(phone, challenge, token)));
    }
}
