using FreeSpace.Application.Security;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Domain.Common;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Security;

public sealed class HmacSessionTokenServiceTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, 123, TimeSpan.Zero);
    private readonly HmacSessionTokenService _service = new(Key);

    [Fact] public void Constructor_ThirtyTwoByteKey_IsAccepted() => Assert.NotNull(new HmacSessionTokenService(new byte[32]));
    [Fact] public void Constructor_ThirtyOneByteKey_Throws() => Assert.Equal("secretKey", TestData.ValidationParameter(() => new HmacSessionTokenService(new byte[31])));
    [Fact] public void Constructor_NullKey_Throws() => Assert.Throws<ArgumentNullException>(() => new HmacSessionTokenService(null!));
    [Fact] public void Constructor_EmptyKey_Throws() => Assert.Throws<DomainValidationException>(() => new HmacSessionTokenService([]));
    [Fact]
    public void Constructor_CopiesTheKey_SoLaterMutationCannotBreakTokens()
    {
        byte[] key = (byte[])Key.Clone();
        HmacSessionTokenService service = new(key);
        string token = service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromHours(1));
        Array.Clear(key);
        Assert.NotNull(service.Validate(token, Now));
    }

    [Fact] public void Issue_ProducesPayloadDotSignature() => Assert.Equal(2, _service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromHours(1)).Split('.').Length);
    [Fact] public void Issue_EmptyUserId_Throws() => Assert.Equal("userId", TestData.ValidationParameter(() => _service.Issue(Guid.Empty, Now, TimeSpan.FromHours(1))));
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(86_400_001)]
    public void Issue_LifetimeOutsideTheAllowedRange_Throws(int milliseconds) => Assert.Equal("lifetime", TestData.ValidationParameter(() => _service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromMilliseconds(milliseconds))));
    [Fact] public void Issue_ExactlyTwentyFourHours_IsAccepted() => Assert.NotNull(_service.Validate(_service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromHours(24)), Now));
    [Fact] public void Issue_TwoTokensForTheSameUser_AreDifferent() { Guid user = Guid.CreateVersion7(); Assert.NotEqual(_service.Issue(user, Now, TimeSpan.FromHours(1)), _service.Issue(user, Now, TimeSpan.FromHours(1))); }
    [Fact] public void Issue_TokenIsUrlSafe() { string token = _service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromHours(1)); Assert.True(token.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')); }

    [Fact]
    public void Validate_FreshToken_ReturnsExactClaims()
    {
        Guid user = Guid.CreateVersion7();
        SessionTokenClaims claims = _service.Validate(_service.Issue(user, Now, TimeSpan.FromMinutes(30)), Now)!;
        Assert.Equal(user, claims.UserId);
        Assert.Equal(Now, claims.IssuedAt);                    // millisecond precision survives the round trip
        Assert.Equal(Now.AddMinutes(30), claims.ExpiresAt);
        Assert.NotEqual(Guid.Empty, claims.TokenId);
    }
    [Theory]
    [InlineData(null)]
    [InlineData("a.b.c")]
    [InlineData("AAAA.")]
    public void Validate_MalformedToken_ReturnsNull(string? token) => Assert.Null(_service.Validate(token, Now));
    [Fact] public void Validate_OneMillisecondBeforeExpiry_IsStillValid() => Assert.NotNull(_service.Validate(_service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromMinutes(1)), Now.AddMinutes(1).AddMilliseconds(-1)));
    [Fact] public void Validate_AtTheExpiryInstant_IsRejected() => Assert.Null(_service.Validate(_service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromMinutes(1)), Now.AddMinutes(1)));
    [Fact]
    public void Validate_TamperedPayload_IsRejected()
    {
        string token = _service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromHours(1));
        char first = token[5];
        string tampered = token[..5] + (first == 'A' ? 'B' : 'A') + token[6..];
        Assert.Null(_service.Validate(tampered, Now));
    }
    [Fact]
    public void Validate_TamperedSignature_IsRejected()
    {
        string token = _service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromHours(1));
        int signatureStart = token.IndexOf('.') + 1;
        char first = token[signatureStart]; // every bit of the first character is significant, unlike the last one
        Assert.Null(_service.Validate(token[..signatureStart] + (first == 'A' ? 'B' : 'A') + token[(signatureStart + 1)..], Now));
    }
    [Fact] public void Validate_TokenFromAnotherKey_IsRejected() => Assert.Null(_service.Validate(new HmacSessionTokenService(new byte[32]).Issue(Guid.CreateVersion7(), Now, TimeSpan.FromHours(1)), Now));
    [Fact] public void Validate_OversizedToken_IsRejectedWithoutThrowing() => Assert.Null(_service.Validate(new string('A', 300) + "." + new string('B', 10), Now));
}

public sealed class HmacSessionTokenCanonicalFormTests
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, 123, TimeSpan.Zero);
    private readonly HmacSessionTokenService _service = new(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray());

    private string NewToken() => _service.Issue(Guid.CreateVersion7(), Now, TimeSpan.FromHours(1));

    /// <summary>Same decoded bytes, different spelling: flips a bit that only lives in the base64 padding.</summary>
    private static string WithFlippedPaddingBit(string segment) => segment[..^1] + Alphabet[Alphabet.IndexOf(segment[^1], StringComparison.Ordinal) ^ 1];

    [Fact]
    public void Validate_SignatureWithNonZeroPaddingBits_IsRejectedEvenThoughItDecodesToTheSameBytes()
    {
        string[] parts = NewToken().Split('.');
        Assert.Null(_service.Validate($"{parts[0]}.{WithFlippedPaddingBit(parts[1])}", Now));
    }

    [Fact]
    public void Validate_PayloadWithNonZeroPaddingBits_IsRejected()
    {
        string[] parts = NewToken().Split('.');
        Assert.Null(_service.Validate($"{WithFlippedPaddingBit(parts[0])}.{parts[1]}", Now));
    }

    [Theory]
    [InlineData(" {0}")]
    [InlineData("{0}\n")]
    [InlineData("{0}\r\n")]
    [InlineData("{0}=")]
    public void Validate_WhitespaceOrExplicitPaddingAroundAValidToken_IsRejected(string template) => Assert.Null(_service.Validate(string.Format(template.Replace("\\n", "\n").Replace("\\r", "\r"), NewToken()), Now));

    [Fact]
    public void Validate_StandardBase64AlphabetInsteadOfUrlSafe_IsRejected()
    {
        string token = "";
        for (int attempt = 0; attempt < 500 && !(token.Contains('-') || token.Contains('_')); attempt++) token = NewToken();
        Assert.True(token.Contains('-') || token.Contains('_'), "test setup: no token with a url-safe character found");
        Assert.Null(_service.Validate(token.Replace('-', '+').Replace('_', '/'), Now));
    }

    [Fact]
    public void Validate_UnmodifiedToken_StillWorks_SoTheStrictDecoderIsNotOverReaching()
    {
        for (int attempt = 0; attempt < 200; attempt++) Assert.NotNull(_service.Validate(NewToken(), Now));
    }
}

