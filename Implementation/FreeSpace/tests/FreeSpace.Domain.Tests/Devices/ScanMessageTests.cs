using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class ScanMessageTests
{
    private static readonly Guid VectorDeviceId = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
    private static byte[] Nonce(int length) => Enumerable.Range(0, length).Select(value => (byte)value).ToArray();

    // ---- Build -----------------------------------------------------------------------------------------------------
    /// <summary>The same vector is asserted by the JavaScript tests (tests/shared/scan-message-vector.json) to keep both sides byte-identical.</summary>
    [Fact]
    public void Build_MatchesTheSharedGoldenVector()
        => Assert.Equal(
            "465331" + "0010" + "000102030405060708090a0b0c0d0e0f" + "0003" + "616263" + "00112233445566778899aabbccddeeff",
            Convert.ToHexStringLower(ScanMessage.Build(Nonce(16), "abc", VectorDeviceId)));
    [Fact] public void Build_RejectsAFifteenByteNonce() => Assert.Equal("nonce", TestData.ValidationParameter(() => ScanMessage.Build(Nonce(15), "abc", VectorDeviceId)));
    [Fact] public void Build_AcceptsASixteenByteNonce() => Assert.Equal(3 + 2 + 16 + 2 + 3 + 16, ScanMessage.Build(Nonce(16), "abc", VectorDeviceId).Length);
    [Fact] public void Build_AcceptsASixtyFourByteNonce() => Assert.Equal(3 + 2 + 64 + 2 + 3 + 16, ScanMessage.Build(Nonce(64), "abc", VectorDeviceId).Length);
    [Fact] public void Build_RejectsASixtyFiveByteNonce() => Assert.Equal("nonce", TestData.ValidationParameter(() => ScanMessage.Build(Nonce(65), "abc", VectorDeviceId)));
    [Fact] public void Build_RejectsAnEmptyToken() => Assert.Equal("qrToken", TestData.ValidationParameter(() => ScanMessage.Build(Nonce(16), "", VectorDeviceId)));
    [Fact] public void Build_AcceptsA128CharacterToken() => Assert.Equal(3 + 2 + 16 + 2 + 128 + 16, ScanMessage.Build(Nonce(16), TestData.Repeat('t', 128), VectorDeviceId).Length);
    [Fact] public void Build_RejectsA129CharacterToken() => Assert.Equal("qrToken", TestData.ValidationParameter(() => ScanMessage.Build(Nonce(16), TestData.Repeat('t', 129), VectorDeviceId)));
    [Fact] public void Build_RejectsAnEmptyDeviceId() => Assert.Equal("deviceId", TestData.ValidationParameter(() => ScanMessage.Build(Nonce(16), "abc", Guid.Empty)));
    [Fact] public void Build_PrefixesTheTokenWithItsUtf8ByteLengthNotItsCharacterCount()
    {
        byte[] message = ScanMessage.Build(Nonce(16), "éé", VectorDeviceId);   // 2 characters, 4 UTF-8 bytes
        int tokenLengthOffset = 3 + 2 + 16;
        Assert.Equal(new byte[] { 0x00, 0x04 }, message[tokenLengthOffset..(tokenLengthOffset + 2)]);
    }

    // ---- Build (encoding properties) ------------------------------------------------------------------------------
    [Fact]
    public void BuildEncoding_MovingABoundaryByteBetweenNonceAndTokenChangesTheMessage()
    {
        // nonce ‖ token is "…abcd" in both calls; only the length prefixes tell the two splits apart.
        byte[] sixteenByteNonce = Nonce(16);
        byte[] seventeenByteNonce = [.. sixteenByteNonce, (byte)'a'];
        Assert.NotEqual(ScanMessage.Build(sixteenByteNonce, "abcd", VectorDeviceId), ScanMessage.Build(seventeenByteNonce, "bcd", VectorDeviceId));
    }
    [Fact] public void BuildEncoding_TrimsTheTokenLikeTheServerDoes() => Assert.Equal(ScanMessage.Build(Nonce(16), "abc", VectorDeviceId), ScanMessage.Build(Nonce(16), "  abc ", VectorDeviceId));
    [Fact] public void BuildEncoding_WritesTheDeviceIdInRfc4122ByteOrder() => Assert.Equal(Convert.FromHexString("00112233445566778899aabbccddeeff"), ScanMessage.Build(Nonce(16), "abc", VectorDeviceId)[^16..]);
    [Fact] public void BuildEncoding_StartsWithTheFormatMarker() => Assert.Equal("FS1", System.Text.Encoding.ASCII.GetString(ScanMessage.Build(Nonce(16), "abc", VectorDeviceId)[..3]));
    [Fact] public void BuildEncoding_ChangingTheDeviceChangesTheMessage() => Assert.NotEqual(ScanMessage.Build(Nonce(16), "abc", VectorDeviceId), ScanMessage.Build(Nonce(16), "abc", Guid.Parse("00112233-4455-6677-8899-aabbccddeef0")));
}
