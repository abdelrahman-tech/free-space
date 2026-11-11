using FreeSpace.Application.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public sealed class PostgresDeviceRepositoryAddTests : DatabaseTestBase
{
    private async Task<Instructor> SeedInstructorAsync()
    {
        Instructor instructor = Samples.Instructor();
        await Users.AddAsync(instructor, None);
        return instructor;
    }

    [Fact]
    public async Task Add_PendingDevice_RoundTripsEveryField()
    {
        Instructor owner = await SeedInstructorAsync();
        Device original = Samples.Device(owner.Id, label: "Dr. Ali's phone", attestationVerified: true);
        await Devices.AddAsync(original, None);
        Device loaded = (await Devices.FindByIdAsync(original.Id, None))!;
        Assert.Equal(owner.Id, loaded.InstructorId);
        Assert.Equal("Dr. Ali's phone", loaded.Label);
        Assert.Equal(original.PublicKey, loaded.PublicKey);
        Assert.Equal(original.KeyFingerprint, loaded.KeyFingerprint);
        Assert.Equal(DeviceStatus.Pending, loaded.Status);
        Assert.True(loaded.AttestationVerified);
        Assert.Equal(original.EnrolledAt, loaded.EnrolledAt);
        Assert.Null(loaded.ApprovedAt);
    }

    [Fact]
    public async Task Add_ApprovedDevice_KeepsItsApprovalTime()
    {
        Instructor owner = await SeedInstructorAsync();
        Device approved = Samples.Device(owner.Id, status: DeviceStatus.Approved);
        await Devices.AddAsync(approved, None);
        Device loaded = (await Devices.FindByIdAsync(approved.Id, None))!;
        Assert.Equal(DeviceStatus.Approved, loaded.Status);
        Assert.Equal(approved.ApprovedAt, loaded.ApprovedAt);
    }

    [Fact]
    public async Task Add_WithoutLabel_StoresNull()
    {
        Instructor owner = await SeedInstructorAsync();
        Device device = Samples.Device(owner.Id, label: null);
        await Devices.AddAsync(device, None);
        Assert.Null((await Devices.FindByIdAsync(device.Id, None))!.Label);
    }

    [Fact]
    public async Task Add_SameKeyTwice_IsAConflict()
    {
        Instructor owner = await SeedInstructorAsync();
        Device first = Samples.Device(owner.Id);
        await Devices.AddAsync(first, None);
        Device duplicate = new(Guid.CreateVersion7(), owner.Id, "copy", first.PublicKey, first.KeyAlgorithm, first.KeyFingerprint, false, DeviceStatus.Pending, Samples.Now, null);
        await Assert.ThrowsAsync<ConflictException>(() => Devices.AddAsync(duplicate, None));
    }

    [Fact]
    public async Task Add_SameKeyForADifferentInstructor_IsStillAConflict()
    {
        Instructor first = await SeedInstructorAsync();
        Instructor second = await SeedInstructorAsync();
        Device device = Samples.Device(first.Id);
        await Devices.AddAsync(device, None);
        Device stolen = new(Guid.CreateVersion7(), second.Id, null, device.PublicKey, device.KeyAlgorithm, device.KeyFingerprint, false, DeviceStatus.Pending, Samples.Now, null);
        await Assert.ThrowsAsync<ConflictException>(() => Devices.AddAsync(stolen, None));
    }

    [Fact] public async Task Add_UnknownInstructor_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => Devices.AddAsync(Samples.Device(Guid.CreateVersion7()), None));
    [Fact] public async Task Add_Null_Throws() => await Assert.ThrowsAsync<ArgumentNullException>(() => Devices.AddAsync(null!, None));

    [Fact]
    public async Task Add_SeveralDevicesForOneInstructor_AreAllStored()
    {
        Instructor owner = await SeedInstructorAsync();
        for (int index = 0; index < 3; index++) await Devices.AddAsync(Samples.Device(owner.Id), None);
        Assert.Equal(3, (await Devices.ListAsync(null, owner.Id, None)).Count);
    }
}

public sealed class PostgresDeviceRepositoryFindTests : DatabaseTestBase
{
    [Fact]
    public async Task FindById_ExistingDevice_IsReturned()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        Assert.Equal(device.Id, (await Devices.FindByIdAsync(device.Id, None))!.Id);
    }

    [Fact] public async Task FindById_UnknownId_ReturnsNull() => Assert.Null(await Devices.FindByIdAsync(Guid.CreateVersion7(), None));
    [Fact] public async Task FindById_EmptyGuid_ReturnsNull() => Assert.Null(await Devices.FindByIdAsync(Guid.Empty, None));

    [Fact]
    public async Task FindById_RevokedDevice_IsStillReturnedAsRevoked()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        device.Revoke();
        await Devices.UpdateAsync(device, None);
        Device loaded = (await Devices.FindByIdAsync(device.Id, None))!;
        Assert.Equal(DeviceStatus.Revoked, loaded.Status);
        Assert.False(loaded.IsUsable());
    }

    [Fact]
    public async Task FindById_LoadedDeviceStillVerifiesSignatures()
    {
        (_, Device original) = await SeedInstructorWithDeviceAsync();
        Device loaded = (await Devices.FindByIdAsync(original.Id, None))!;
        Assert.True(loaded.IsUsable());
        Assert.NotNull(loaded.PublicKey);
    }

    [Fact]
    public async Task FindByFingerprint_ExistingKey_IsFound()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        Assert.Equal(device.Id, (await Devices.FindByFingerprintAsync(device.KeyFingerprint, None))!.Id);
    }

    [Fact] public async Task FindByFingerprint_Unknown_ReturnsNull() => Assert.Null(await Devices.FindByFingerprintAsync(new string('a', 64), None));
    [Fact] public async Task FindByFingerprint_Empty_ReturnsNull() => Assert.Null(await Devices.FindByFingerprintAsync(string.Empty, None));
    [Fact] public async Task FindByFingerprint_Null_ReturnsNull() => Assert.Null(await Devices.FindByFingerprintAsync(null!, None));

    [Fact]
    public async Task FindByFingerprint_UpperCaseFingerprint_DoesNotMatch()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        Assert.Null(await Devices.FindByFingerprintAsync(device.KeyFingerprint.ToUpperInvariant(), None));
    }

    [Fact]
    public async Task FindByFingerprint_InjectionAttempt_ReturnsNull()
    {
        await SeedInstructorWithDeviceAsync();
        Assert.Null(await Devices.FindByFingerprintAsync("' OR '1'='1", None));
    }
}

public sealed class PostgresDeviceRepositoryListTests : DatabaseTestBase
{
    [Fact] public async Task List_EmptyDatabase_ReturnsNothing() => Assert.Empty(await Devices.ListAsync(null, null, None));

    [Fact]
    public async Task List_WithoutFilters_ReturnsEveryDevice()
    {
        await SeedInstructorWithDeviceAsync();
        await SeedInstructorWithDeviceAsync();
        Assert.Equal(2, (await Devices.ListAsync(null, null, None)).Count);
    }

    [Fact]
    public async Task List_StatusFilter_ReturnsOnlyThatStatus()
    {
        (Instructor owner, _) = await SeedInstructorWithDeviceAsync();
        await Devices.AddAsync(Samples.Device(owner.Id, status: DeviceStatus.Pending), None);
        IReadOnlyList<Device> pending = await Devices.ListAsync(DeviceStatus.Pending, null, None);
        Assert.Equal(1, pending.Count);
        Assert.Equal(DeviceStatus.Pending, pending[0].Status);
    }

    [Fact]
    public async Task List_InstructorFilter_ReturnsOnlyThatInstructorsDevices()
    {
        (Instructor first, Device firstDevice) = await SeedInstructorWithDeviceAsync();
        await SeedInstructorWithDeviceAsync();
        IReadOnlyList<Device> mine = await Devices.ListAsync(null, first.Id, None);
        Assert.Equal(firstDevice.Id, Assert.Single(mine).Id);
    }

    [Fact]
    public async Task List_BothFilters_AreCombinedWithAnd()
    {
        (Instructor owner, _) = await SeedInstructorWithDeviceAsync();
        Device pending = Samples.Device(owner.Id, status: DeviceStatus.Pending);
        await Devices.AddAsync(pending, None);
        IReadOnlyList<Device> result = await Devices.ListAsync(DeviceStatus.Pending, owner.Id, None);
        Assert.Equal(pending.Id, Assert.Single(result).Id);
        Assert.Empty(await Devices.ListAsync(DeviceStatus.Revoked, owner.Id, None));
    }

    [Fact] public async Task List_UnknownInstructor_ReturnsNothing() { await SeedInstructorWithDeviceAsync(); Assert.Empty(await Devices.ListAsync(null, Guid.CreateVersion7(), None)); }

    [Fact]
    public async Task List_IsOrderedByEnrolmentTimeThenId()
    {
        Instructor owner = Samples.Instructor();
        await Users.AddAsync(owner, None);
        Device later = Samples.Device(owner.Id, label: "later");
        Device template = Samples.Device(owner.Id, label: "earlier");
        Device earlier = new(template.Id, owner.Id, "earlier", template.PublicKey, template.KeyAlgorithm, template.KeyFingerprint, false, DeviceStatus.Pending, Samples.Now.AddHours(-1), null);
        await Devices.AddAsync(later, None);
        await Devices.AddAsync(earlier, None);
        Assert.Equal(new[] { earlier.Id, later.Id }, (await Devices.ListAsync(null, owner.Id, None)).Select(device => device.Id).ToArray());
    }
}

public sealed class PostgresDeviceRepositoryUpdateTests : DatabaseTestBase
{
    [Fact]
    public async Task Update_Approve_PersistsStatusAndApprovalTime()
    {
        Instructor owner = Samples.Instructor();
        await Users.AddAsync(owner, None);
        Device device = Samples.Device(owner.Id);
        await Devices.AddAsync(device, None);
        device.Approve(Samples.Now.AddMinutes(5));
        await Devices.UpdateAsync(device, None);
        Device loaded = (await Devices.FindByIdAsync(device.Id, None))!;
        Assert.Equal(DeviceStatus.Approved, loaded.Status);
        Assert.Equal(Samples.Now.AddMinutes(5), loaded.ApprovedAt);
    }

    [Fact]
    public async Task Update_Revoke_PersistsStatus()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        device.Revoke();
        await Devices.UpdateAsync(device, None);
        Assert.Equal(DeviceStatus.Revoked, (await Devices.FindByIdAsync(device.Id, None))!.Status);
    }

    [Fact]
    public async Task Update_RevokedKeepsTheOriginalApprovalTime()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        device.Revoke();
        await Devices.UpdateAsync(device, None);
        Assert.Equal(device.ApprovedAt, (await Devices.FindByIdAsync(device.Id, None))!.ApprovedAt);
    }

    [Fact]
    public async Task Update_RevokingAPendingDevice_IsAllowedByTheConstraint()
    {
        Instructor owner = Samples.Instructor();
        await Users.AddAsync(owner, None);
        Device pending = Samples.Device(owner.Id);
        await Devices.AddAsync(pending, None);
        pending.Revoke();
        await Devices.UpdateAsync(pending, None);
        Assert.Equal(DeviceStatus.Revoked, (await Devices.FindByIdAsync(pending.Id, None))!.Status);
    }

    [Fact] public async Task Update_UnknownDevice_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => Devices.UpdateAsync(Samples.Device(Guid.CreateVersion7()), None));

    [Fact]
    public async Task Update_OneDevice_DoesNotTouchTheOthers()
    {
        Instructor owner = Samples.Instructor();
        await Users.AddAsync(owner, None);
        Device first = Samples.Device(owner.Id);
        Device second = Samples.Device(owner.Id);
        await Devices.AddAsync(first, None);
        await Devices.AddAsync(second, None);
        first.Approve(Samples.Now);
        await Devices.UpdateAsync(first, None);
        Assert.Equal(DeviceStatus.Pending, (await Devices.FindByIdAsync(second.Id, None))!.Status);
    }

    [Fact]
    public async Task Update_DoesNotChangeTheKeyOrOwner()
    {
        (Instructor owner, Device device) = await SeedInstructorWithDeviceAsync();
        device.Revoke();
        await Devices.UpdateAsync(device, None);
        Device loaded = (await Devices.FindByIdAsync(device.Id, None))!;
        Assert.Equal(device.PublicKey, loaded.PublicKey);
        Assert.Equal(owner.Id, loaded.InstructorId);
    }
}

public sealed class PostgresScanChallengeRepositoryAddTests : DatabaseTestBase
{
    [Fact]
    public async Task Add_Challenge_RoundTripsEveryField()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge original = Samples.Challenge(device.Id);
        await Challenges.AddAsync(original, None);
        ScanChallenge loaded = (await Challenges.FindByIdAsync(original.Id, None))!;
        Assert.Equal(device.Id, loaded.DeviceId);
        Assert.Equal(original.Nonce.ToArray(), loaded.Nonce.ToArray());
        Assert.Equal(original.IssuedAt, loaded.IssuedAt);
        Assert.Equal(original.ExpiresAt, loaded.ExpiresAt);
        Assert.False(loaded.Consumed);
    }

    [Fact] public async Task Add_UnknownDevice_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => Challenges.AddAsync(Samples.Challenge(Guid.CreateVersion7()), None));

    [Fact]
    public async Task Add_SameIdTwice_IsAConflict()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge challenge = Samples.Challenge(device.Id);
        await Challenges.AddAsync(challenge, None);
        await Assert.ThrowsAsync<ConflictException>(() => Challenges.AddAsync(challenge, None));
    }

    [Fact]
    public async Task Add_SameNonceTwice_IsAConflict()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge first = Samples.Challenge(device.Id);
        await Challenges.AddAsync(first, None);
        ScanChallenge sameNonce = new(Guid.CreateVersion7(), device.Id, first.Nonce.ToArray(), Samples.Now, Samples.Now.AddMinutes(1), false);
        await Assert.ThrowsAsync<ConflictException>(() => Challenges.AddAsync(sameNonce, None));
    }

    [Fact]
    public async Task Add_AlreadyConsumedChallenge_IsStoredAsConsumed()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge consumed = new(Guid.CreateVersion7(), device.Id, new byte[32].Select((_, index) => (byte)(index + 1)).ToArray(), Samples.Now, Samples.Now.AddMinutes(1), true);
        await Challenges.AddAsync(consumed, None);
        Assert.True((await Challenges.FindByIdAsync(consumed.Id, None))!.Consumed);
    }

    [Fact] public async Task Add_Null_Throws() => await Assert.ThrowsAsync<ArgumentNullException>(() => Challenges.AddAsync(null!, None));
}

public sealed class PostgresScanChallengeRepositoryTryConsumeTests : DatabaseTestBase
{
    private async Task<ScanChallenge> SeedChallengeAsync(TimeSpan? lifetime = null)
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge challenge = Samples.Challenge(device.Id, lifetime);
        await Challenges.AddAsync(challenge, None);
        return challenge;
    }

    [Fact]
    public async Task TryConsume_FreshChallenge_SucceedsOnce()
    {
        ScanChallenge challenge = await SeedChallengeAsync();
        Assert.True(await Challenges.TryConsumeAsync(challenge.Id, Samples.Now.AddSeconds(30), None));
        Assert.True((await Challenges.FindByIdAsync(challenge.Id, None))!.Consumed);
    }

    [Fact]
    public async Task TryConsume_SecondAttempt_Fails()
    {
        ScanChallenge challenge = await SeedChallengeAsync();
        await Challenges.TryConsumeAsync(challenge.Id, Samples.Now, None);
        Assert.False(await Challenges.TryConsumeAsync(challenge.Id, Samples.Now, None));
    }

    [Fact]
    public async Task TryConsume_ExactlyAtExpiry_StillSucceeds()
    {
        ScanChallenge challenge = await SeedChallengeAsync(TimeSpan.FromMinutes(2));
        Assert.True(await Challenges.TryConsumeAsync(challenge.Id, challenge.ExpiresAt, None));
    }

    [Fact]
    public async Task TryConsume_OneMicrosecondAfterExpiry_Fails()
    {
        ScanChallenge challenge = await SeedChallengeAsync(TimeSpan.FromMinutes(2));
        Assert.False(await Challenges.TryConsumeAsync(challenge.Id, challenge.ExpiresAt.AddTicks(10), None));
    }

    [Fact]
    public async Task TryConsume_ExpiredChallenge_IsNotMarkedConsumed()
    {
        ScanChallenge challenge = await SeedChallengeAsync();
        await Challenges.TryConsumeAsync(challenge.Id, challenge.ExpiresAt.AddMinutes(10), None);
        Assert.False((await Challenges.FindByIdAsync(challenge.Id, None))!.Consumed);
    }

    [Fact] public async Task TryConsume_UnknownChallenge_ReturnsFalse() => Assert.False(await Challenges.TryConsumeAsync(Guid.CreateVersion7(), Samples.Now, None));

    [Fact]
    public async Task TryConsume_TwentyConcurrentCallers_ExactlyOneWins()
    {
        ScanChallenge challenge = await SeedChallengeAsync();
        bool[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Challenges.TryConsumeAsync(challenge.Id, Samples.Now.AddSeconds(1), None)));
        Assert.Equal(1, results.Count(won => won));
    }

    [Fact]
    public async Task TryConsume_ConsumingOneChallenge_LeavesOthersUsable()
    {
        ScanChallenge first = await SeedChallengeAsync();
        ScanChallenge second = await SeedChallengeAsync();
        await Challenges.TryConsumeAsync(first.Id, Samples.Now, None);
        Assert.True(await Challenges.TryConsumeAsync(second.Id, Samples.Now, None));
    }
}

public sealed class PostgresScanChallengeRepositoryMaintenanceTests : DatabaseTestBase
{
    [Fact]
    public async Task FindById_UnknownChallenge_ReturnsNull() => Assert.Null(await Challenges.FindByIdAsync(Guid.CreateVersion7(), None));

    [Fact]
    public async Task FindById_EmptyGuid_ReturnsNull() => Assert.Null(await Challenges.FindByIdAsync(Guid.Empty, None));

    [Fact]
    public async Task FindById_NonceComesBackByteForByte()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge challenge = Samples.Challenge(device.Id);
        await Challenges.AddAsync(challenge, None);
        Assert.Equal(challenge.Nonce.ToArray(), (await Challenges.FindByIdAsync(challenge.Id, None))!.Nonce.ToArray());
    }

    [Fact]
    public async Task FindById_SeveralChallenges_ReturnsTheRequestedOne()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge first = Samples.Challenge(device.Id);
        ScanChallenge second = Samples.Challenge(device.Id);
        await Challenges.AddAsync(first, None);
        await Challenges.AddAsync(second, None);
        Assert.Equal(second.Id, (await Challenges.FindByIdAsync(second.Id, None))!.Id);
    }

    [Fact]
    public async Task FindById_ConsumedFlagIsReported()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge challenge = Samples.Challenge(device.Id);
        await Challenges.AddAsync(challenge, None);
        await Challenges.TryConsumeAsync(challenge.Id, Samples.Now, None);
        Assert.True((await Challenges.FindByIdAsync(challenge.Id, None))!.Consumed);
    }

    [Fact]
    public async Task DeleteExpired_RemovesOnlyChallengesExpiredBeforeTheCutoff()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge old = Samples.Challenge(device.Id, TimeSpan.FromMinutes(1), Samples.Now.AddHours(-2));
        ScanChallenge fresh = Samples.Challenge(device.Id, TimeSpan.FromMinutes(1), Samples.Now);
        await Challenges.AddAsync(old, None);
        await Challenges.AddAsync(fresh, None);
        Assert.Equal(1, await Challenges.DeleteExpiredAsync(Samples.Now.AddMinutes(-30), None));
        Assert.Null(await Challenges.FindByIdAsync(old.Id, None));
        Assert.NotNull(await Challenges.FindByIdAsync(fresh.Id, None));
    }

    [Fact] public async Task DeleteExpired_NothingExpired_ReturnsZero() => Assert.Equal(0, await Challenges.DeleteExpiredAsync(Samples.Now, None));

    [Fact]
    public async Task DeleteExpired_ChallengeExpiringExactlyAtTheCutoff_IsKept()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge challenge = Samples.Challenge(device.Id, TimeSpan.FromMinutes(1), Samples.Now);
        await Challenges.AddAsync(challenge, None);
        Assert.Equal(0, await Challenges.DeleteExpiredAsync(challenge.ExpiresAt, None));
    }

    [Fact]
    public async Task DeleteExpired_ConsumedButExpired_IsAlsoRemoved()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        ScanChallenge challenge = Samples.Challenge(device.Id, TimeSpan.FromMinutes(1), Samples.Now.AddHours(-1));
        await Challenges.AddAsync(challenge, None);
        await Challenges.TryConsumeAsync(challenge.Id, challenge.IssuedAt, None);
        Assert.Equal(1, await Challenges.DeleteExpiredAsync(Samples.Now, None));
    }

    [Fact]
    public async Task DeleteExpired_IsIdempotent()
    {
        (_, Device device) = await SeedInstructorWithDeviceAsync();
        await Challenges.AddAsync(Samples.Challenge(device.Id, TimeSpan.FromMinutes(1), Samples.Now.AddHours(-1)), None);
        await Challenges.DeleteExpiredAsync(Samples.Now, None);
        Assert.Equal(0, await Challenges.DeleteExpiredAsync(Samples.Now, None));
    }
}
