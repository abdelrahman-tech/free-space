using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class ScanChallengeTests
{
    private static readonly Guid DeviceId = Guid.CreateVersion7();
    private static ScanChallenge Build(int nonceLength = 32, TimeSpan? lifetime = null, bool consumed = false, Guid? id = null, Guid? deviceId = null)
        => new(id ?? Guid.CreateVersion7(), deviceId ?? DeviceId, new byte[nonceLength], TestData.Now, TestData.Now + (lifetime ?? TimeSpan.FromSeconds(60)), consumed);

    // ---- Constructor -----------------------------------------------------------------------------------------------
    [Fact] public void Constructor_RejectsAFifteenByteNonce() => Assert.Equal("nonce", TestData.ValidationParameter(() => Build(15)));
    [Fact] public void Constructor_AcceptsASixteenByteNonce() => Assert.Equal(16, Build(16).Nonce.Length);
    [Fact] public void Constructor_AcceptsASixtyFourByteNonce() => Assert.Equal(64, Build(64).Nonce.Length);
    [Fact] public void Constructor_RejectsASixtyFiveByteNonce() => Assert.Equal("nonce", TestData.ValidationParameter(() => Build(65)));
    [Fact] public void Constructor_RejectsANullNonce() => Assert.Throws<ArgumentNullException>(() => new ScanChallenge(Guid.NewGuid(), DeviceId, null!, TestData.Now, TestData.Now.AddSeconds(5), false));
    [Fact] public void Constructor_RejectsExpiryEqualToIssueTime() => Assert.Equal("expiresAt", TestData.ValidationParameter(() => Build(lifetime: TimeSpan.Zero)));
    [Fact] public void Constructor_RejectsExpiryBeforeIssueTime() => Assert.Equal("expiresAt", TestData.ValidationParameter(() => Build(lifetime: TimeSpan.FromSeconds(-1))));
    [Fact] public void Constructor_AcceptsExactlyFiveMinutes() => Assert.Equal(TestData.Now.AddMinutes(5), Build(lifetime: TimeSpan.FromMinutes(5)).ExpiresAt);
    [Fact] public void Constructor_RejectsFiveMinutesPlusOneTick() => Assert.Equal("expiresAt", TestData.ValidationParameter(() => Build(lifetime: TimeSpan.FromMinutes(5) + TimeSpan.FromTicks(1))));
    [Fact] public void Constructor_RejectsAnEmptyDeviceId() => Assert.Equal("deviceId", TestData.ValidationParameter(() => Build(deviceId: Guid.Empty)));

    // ---- Issue -----------------------------------------------------------------------------------------------------
    [Fact] public void Issue_UsesTheDefaultSixtySecondLifetime() => Assert.Equal(TestData.Now.AddSeconds(60), ScanChallenge.Issue(DeviceId, TestData.Now).ExpiresAt);
    [Fact] public void Issue_HonoursACustomLifetime() => Assert.Equal(TestData.Now.AddSeconds(10), ScanChallenge.Issue(DeviceId, TestData.Now, TimeSpan.FromSeconds(10)).ExpiresAt);
    [Fact] public void Issue_RejectsAZeroLifetime() => Assert.Equal("lifetime", TestData.ValidationParameter(() => ScanChallenge.Issue(DeviceId, TestData.Now, TimeSpan.Zero)));
    [Fact] public void Issue_RejectsANegativeLifetime() => Assert.Equal("lifetime", TestData.ValidationParameter(() => ScanChallenge.Issue(DeviceId, TestData.Now, TimeSpan.FromSeconds(-5))));
    [Fact] public void Issue_RejectsALifetimeOverFiveMinutes() => Assert.Equal("lifetime", TestData.ValidationParameter(() => ScanChallenge.Issue(DeviceId, TestData.Now, TimeSpan.FromMinutes(5.01))));
    [Fact] public void Issue_AcceptsExactlyFiveMinutes() => Assert.Equal(TestData.Now.AddMinutes(5), ScanChallenge.Issue(DeviceId, TestData.Now, TimeSpan.FromMinutes(5)).ExpiresAt);
    [Fact] public void Issue_GeneratesA256BitNonce() => Assert.Equal(32, ScanChallenge.Issue(DeviceId, TestData.Now).Nonce.Length);
    [Fact] public void Issue_GeneratesADifferentNonceEachTime() => Assert.False(ScanChallenge.Issue(DeviceId, TestData.Now).Nonce.Span.SequenceEqual(ScanChallenge.Issue(DeviceId, TestData.Now).Nonce.Span));
    [Fact] public void Issue_StartsUnconsumed() => Assert.False(ScanChallenge.Issue(DeviceId, TestData.Now).Consumed);
    [Fact] public void Issue_RejectsAnEmptyDeviceId() => Assert.Equal("deviceId", TestData.ValidationParameter(() => ScanChallenge.Issue(Guid.Empty, TestData.Now)));

    // ---- IsValid ---------------------------------------------------------------------------------------------------
    [Fact] public void IsValid_IsTrueAtIssueTime() => Assert.True(Build().IsValid(TestData.Now));
    [Fact] public void IsValid_IsTrueAtTheExpiryInstant() => Assert.True(Build().IsValid(TestData.Now.AddSeconds(60)));
    [Fact] public void IsValid_IsFalseOneTickAfterExpiry() => Assert.False(Build().IsValid(TestData.Now.AddSeconds(60).AddTicks(1)));
    [Fact] public void IsValid_IsFalseOnceConsumed() { ScanChallenge challenge = Build(); challenge.Consume(); Assert.False(challenge.IsValid(TestData.Now)); }
    [Fact] public void IsValid_IsFalseForAChallengeLoadedAsConsumed() => Assert.False(Build(consumed: true).IsValid(TestData.Now));
    [Fact] public void IsValid_ComparesInstantsAcrossTimeZones() => Assert.True(Build().IsValid(TestData.Now.ToOffset(TimeSpan.FromHours(2)).AddSeconds(30)));
    [Fact] public void IsValid_DoesNotRejectASmallClockSkewBeforeIssueTime() => Assert.True(Build().IsValid(TestData.Now.AddMilliseconds(-50)));

    // ---- Consume ---------------------------------------------------------------------------------------------------
    [Fact] public void Consume_MarksTheChallengeUsed() { ScanChallenge challenge = Build(); challenge.Consume(); Assert.True(challenge.Consumed); }
    [Fact] public void Consume_ASecondCallIsAReplayAndThrows() { ScanChallenge challenge = Build(); challenge.Consume(); Assert.Throws<InvalidStateException>(challenge.Consume); }
    [Fact] public void Consume_ThrowsForAChallengeLoadedAsConsumed() => Assert.Throws<InvalidStateException>(Build(consumed: true).Consume);
    [Fact] public void Consume_KeepsTheNonce() { ScanChallenge challenge = Build(); byte[] before = challenge.Nonce.ToArray(); challenge.Consume(); Assert.Equal(before, challenge.Nonce.ToArray()); }
    [Fact] public void Consume_DoesNotChangeTheExpiry() { ScanChallenge challenge = Build(); DateTimeOffset expiry = challenge.ExpiresAt; challenge.Consume(); Assert.Equal(expiry, challenge.ExpiresAt); }

    // ---- Nonce -----------------------------------------------------------------------------------------------------
    [Fact]
    public void Nonce_IsCopiedSoLaterMutationOfTheSourceDoesNotLeakIn()
    {
        byte[] source = new byte[32];
        ScanChallenge challenge = new(Guid.NewGuid(), DeviceId, source, TestData.Now, TestData.Now.AddSeconds(5), false);
        source[0] = 0xFF;
        Assert.Equal(0, challenge.Nonce.Span[0]);
    }
    [Fact] public void Nonce_HasTheRequestedLength() => Assert.Equal(40, Build(40).Nonce.Length);
    [Fact] public void Nonce_ReadsAreEqual() { ScanChallenge challenge = Build(); Assert.True(challenge.Nonce.Span.SequenceEqual(challenge.Nonce.Span)); }
    [Fact] public void Nonce_PreservesTheBytes() { byte[] source = Enumerable.Range(0, 20).Select(value => (byte)value).ToArray(); ScanChallenge challenge = new(Guid.NewGuid(), DeviceId, source, TestData.Now, TestData.Now.AddSeconds(5), false); Assert.Equal(source, challenge.Nonce.ToArray()); }
    [Fact] public void Nonce_OfAFreshChallengeIsNotAllZeros() => Assert.True(ScanChallenge.Issue(DeviceId, TestData.Now).Nonce.ToArray().Any(value => value != 0));
}
