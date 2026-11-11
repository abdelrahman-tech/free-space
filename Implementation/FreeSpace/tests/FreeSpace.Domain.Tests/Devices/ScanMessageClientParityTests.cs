using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

/// <summary>
/// The browser (wwwroot/js/core/scan-message.js) must build byte-identical messages, or every real check-in fails signature
/// verification. The JavaScript tests pin the same vector and the same edge behaviours; this class pins the server's side.
/// </summary>
public sealed class ScanMessageClientParityTests
{
    private static readonly Guid Device = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301");
    private static byte[] CountingNonce => Enumerable.Range(0, 32).Select(index => (byte)index).ToArray();

    [Fact]
    public void Parity_SharedVector_MatchesTheHexPinnedInTheJavaScriptTests()
    {
        string hex = Convert.ToHexString(ScanMessage.Build(CountingNonce, "AbCdEfGh01234567_-xyz", Device)).ToLowerInvariant();
        Assert.Equal(
            "465331" + "0020" + "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f" +
            "0015" + Convert.ToHexString("AbCdEfGh01234567_-xyz"u8).ToLowerInvariant() + "3f2504e04f8911d39a0c0305e82c3301",
            hex);
    }

    [Fact]
    public void Parity_UppercaseGuid_ParsesToTheSameBytesAsLowercase()
        => Assert.Equal(
            ScanMessage.Build(CountingNonce, "AbCdEfGh01234567", Guid.Parse("3F2504E0-4F89-11D3-9A0C-0305E82C3301")),
            ScanMessage.Build(CountingNonce, "AbCdEfGh01234567", Device));

    [Fact]
    public void Parity_TokenLengthPrefix_CountsUtf8BytesNotCharacters()
    {
        byte[] message = ScanMessage.Build(CountingNonce, new string('é', 10), Device);
        int prefixOffset = 3 + 2 + 32;
        Assert.Equal(20, (message[prefixOffset] << 8) | message[prefixOffset + 1]);
    }

    [Fact]
    public void Parity_PaddedToken_IsTrimmedBeforeEncoding()
        => Assert.Equal(
            ScanMessage.Build(CountingNonce, "AbCdEfGh01234567", Device),
            ScanMessage.Build(CountingNonce, "  AbCdEfGh01234567  ", Device));

    [Fact]
    public void Parity_ControlCharacterInToken_IsRejected()
        => Assert.Throws<DomainValidationException>(() => ScanMessage.Build(CountingNonce, "abc\u0000defghijklmnop", Device));

    [Fact]
    public void Parity_NonceBounds_AreSixteenToSixtyFourBytesInclusive()
    {
        Assert.Equal(3 + 2 + 16 + 2 + 16 + 16, ScanMessage.Build(new byte[16], new string('a', 16), Device).Length);
        Assert.Equal(3 + 2 + 64 + 2 + 16 + 16, ScanMessage.Build(new byte[64], new string('a', 16), Device).Length);
        Assert.Throws<DomainValidationException>(() => ScanMessage.Build(new byte[15], new string('a', 16), Device));
        Assert.Throws<DomainValidationException>(() => ScanMessage.Build(new byte[65], new string('a', 16), Device));
    }

    [Fact]
    public void Parity_TokenLongerThanOneHundredTwentyEightCharacters_IsRejectedAndExactlyThatLongAccepted()
    {
        Assert.Equal(3 + 2 + 32 + 2 + 128 + 16, ScanMessage.Build(CountingNonce, new string('a', 128), Device).Length);
        Assert.Throws<DomainValidationException>(() => ScanMessage.Build(CountingNonce, new string('a', 129), Device));
    }

    [Fact]
    public void Parity_NilDeviceId_IsRejected() => Assert.Throws<DomainValidationException>(() => ScanMessage.Build(CountingNonce, "AbCdEfGh01234567", Guid.Empty));
}
