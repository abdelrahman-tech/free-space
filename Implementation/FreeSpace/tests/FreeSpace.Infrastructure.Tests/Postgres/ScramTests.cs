using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

/// <summary>Uses the SCRAM-SHA-256 example of RFC 7677 §3 (user "user", password "pencil") as the known-answer vector.</summary>
public sealed class ScramSha256ClientTests
{
    private const string Nonce = "rOprNGfwEbeRWgbNEkqO";
    private const string ServerFirst = "r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096";
    private const string ExpectedClientFinal = "c=biws,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,p=dHzbZapWIk4jUhN+Ute9ytag9zjfMHgsqmmiz7AndVQ=";
    private const string ServerFinal = "v=6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=";

    private static ScramSha256Client RfcClient() => new("pencil", Nonce, "user");

    [Fact] public void ClientFirstMessage_MatchesTheRfcVector() => Assert.Equal("n,,n=user,r=rOprNGfwEbeRWgbNEkqO", RfcClient().ClientFirstMessage);
    [Fact] public void ClientFirstMessage_DefaultUsernameIsEmptyBecausePostgresUsesTheStartupUser() => Assert.Equal("n,,n=,r=abc", new ScramSha256Client("pw", "abc").ClientFirstMessage);
    [Fact] public void ClientFirstMessage_EscapesEqualsAndCommaInTheUsername() => Assert.Equal("n,,n=a=3Db=2Cc,r=abc", new ScramSha256Client("pw", "abc", "a=b,c").ClientFirstMessage);
    [Fact] public void ClientFirstMessage_GeneratedNonceIsTwentyFourBase64Characters() => Assert.Equal(24, new ScramSha256Client("pw").ClientFirstMessage.Split("r=")[1].Length);
    [Fact] public void ClientFirstMessage_TwoClientsUseDifferentNonces() => Assert.NotEqual(new ScramSha256Client("pw").ClientFirstMessage, new ScramSha256Client("pw").ClientFirstMessage);
    [Fact] public void ClientFirstMessage_DeclaresNoChannelBinding() => Assert.True(new ScramSha256Client("pw").ClientFirstMessage.StartsWith("n,,", StringComparison.Ordinal));

    [Fact] public void Constructor_NullPassword_Throws() => Assert.Throws<ArgumentNullException>(() => new ScramSha256Client(null!));
    [Theory]
    [InlineData("")]
    [InlineData("a,b")]
    [InlineData("a b")]
    [InlineData("a\0b")]
    [InlineData("é")]
    public void Constructor_InvalidNonce_Throws(string nonce) => Assert.Throws<ArgumentException>(() => new ScramSha256Client("pw", nonce));
    [Fact] public void Constructor_EmptyPassword_IsAllowedAtThisLevel() => Assert.NotNull(new ScramSha256Client(string.Empty, Nonce));
    [Fact]
    public void Constructor_NonAsciiPassword_IsNormalisedWithNfkc()
    {
        string fullWidth = new ScramSha256Client("ｐｅｎｃｉｌ", Nonce, "user").CreateClientFinalMessage(ServerFirst);
        Assert.Equal(ExpectedClientFinal, fullWidth);
    }

    [Fact] public void CreateClientFinalMessage_MatchesTheRfcVector() => Assert.Equal(ExpectedClientFinal, RfcClient().CreateClientFinalMessage(ServerFirst));
    [Fact] public void CreateClientFinalMessage_WrongPassword_ProducesADifferentProof() => Assert.NotEqual(ExpectedClientFinal, new ScramSha256Client("pencil!", Nonce, "user").CreateClientFinalMessage(ServerFirst));
    [Fact] public void CreateClientFinalMessage_UsesTheBase64OfTheNoBindingHeaderAsChannelBinding() => Assert.True(RfcClient().CreateClientFinalMessage(ServerFirst).StartsWith("c=biws,", StringComparison.Ordinal));
    [Fact] public void CreateClientFinalMessage_EchoesTheCombinedNonce() => Assert.Contains("r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,p=", RfcClient().CreateClientFinalMessage(ServerFirst));
    [Fact] public void CreateClientFinalMessage_IsDeterministicForIdenticalInputs() => Assert.Equal(RfcClient().CreateClientFinalMessage(ServerFirst), RfcClient().CreateClientFinalMessage(ServerFirst));
    [Fact] public void CreateClientFinalMessage_AtTheMinimumIterationCount_IsAccepted() => Assert.NotNull(RfcClient().CreateClientFinalMessage("r=rOprNGfwEbeRWgbNEkqO%srv,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096"));

    [Fact]
    public void VerifyServerFinalMessage_MatchesTheRfcVector()
    {
        ScramSha256Client client = RfcClient();
        client.CreateClientFinalMessage(ServerFirst);
        client.VerifyServerFinalMessage(ServerFinal);
    }

    [Fact] public void VerifyServerFinalMessage_BeforeTheClientFinalMessage_Throws() => Assert.Throws<InvalidOperationException>(() => RfcClient().VerifyServerFinalMessage(ServerFinal));
    [Fact]
    public void VerifyServerFinalMessage_WrongSignature_ThrowsBecauseTheServerIsAnImpostor()
    {
        ScramSha256Client client = RfcClient();
        client.CreateClientFinalMessage(ServerFirst);
        Assert.Throws<PgProtocolException>(() => client.VerifyServerFinalMessage("v=7rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4="));
    }

    [Fact]
    public void VerifyServerFinalMessage_ServerReportedError_Throws()
    {
        ScramSha256Client client = RfcClient();
        client.CreateClientFinalMessage(ServerFirst);
        PgProtocolException error = Assert.Throws<PgProtocolException>(() => client.VerifyServerFinalMessage("e=invalid-proof"));
        Assert.Contains("invalid-proof", error.Message);
    }

    [Fact]
    public void VerifyServerFinalMessage_MissingSignature_Throws()
    {
        ScramSha256Client client = RfcClient();
        client.CreateClientFinalMessage(ServerFirst);
        Assert.Throws<PgProtocolException>(() => client.VerifyServerFinalMessage("x=y"));
    }

    [Fact]
    public void VerifyServerFinalMessage_SignatureThatIsNotBase64_Throws()
    {
        ScramSha256Client client = RfcClient();
        client.CreateClientFinalMessage(ServerFirst);
        Assert.Throws<PgProtocolException>(() => client.VerifyServerFinalMessage("v=!!!"));
    }

    [Fact]
    public void VerifyServerFinalMessage_TruncatedSignature_Throws()
    {
        ScramSha256Client client = RfcClient();
        client.CreateClientFinalMessage(ServerFirst);
        Assert.Throws<PgProtocolException>(() => client.VerifyServerFinalMessage("v=6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4"));
    }
}

public sealed class ScramSha256ServerFirstValidationTests
{
    private const string ServerFirst = "r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096";
    private static ScramSha256Client RfcClient() => new("pencil", "rOprNGfwEbeRWgbNEkqO", "user");

    [Fact] public void CreateClientFinalMessage_ServerNonceThatDoesNotExtendOurs_Throws() => Assert.Throws<PgProtocolException>(() => RfcClient().CreateClientFinalMessage("r=XXXXXXXXXXXXXXXXXXXX3rfcNHYJY1ZVvWVs7j,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096"));
    [Fact] public void CreateClientFinalMessage_NonceEqualToOurs_Throws() => Assert.Throws<PgProtocolException>(() => RfcClient().CreateClientFinalMessage("r=rOprNGfwEbeRWgbNEkqO,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096"));
    [Theory]
    [InlineData("4095")]
    [InlineData("10000001")]
    [InlineData("-4096")]
    [InlineData("4096x")]
    public void CreateClientFinalMessage_UnacceptableIterationCount_Throws(string iterations)
        => Assert.Throws<PgProtocolException>(() => RfcClient().CreateClientFinalMessage($"r=rOprNGfwEbeRWgbNEkqO%srv,s=W22ZaJ0SNY7soEsUEjb6gQ==,i={iterations}"));
    [Fact] public void CreateClientFinalMessage_SaltThatIsNotBase64_Throws() => Assert.Throws<PgProtocolException>(() => RfcClient().CreateClientFinalMessage("r=rOprNGfwEbeRWgbNEkqO%srv,s=***,i=4096"));
    [Fact] public void CreateClientFinalMessage_MissingIterations_Throws() => Assert.Throws<PgProtocolException>(() => RfcClient().CreateClientFinalMessage("r=rOprNGfwEbeRWgbNEkqO%srv,s=W22ZaJ0SNY7soEsUEjb6gQ=="));
    [Fact] public void CreateClientFinalMessage_MandatoryExtension_Throws() => Assert.Throws<PgProtocolException>(() => RfcClient().CreateClientFinalMessage("m=ext," + ServerFirst));
    [Fact] public void CreateClientFinalMessage_MalformedAttribute_Throws() => Assert.Throws<PgProtocolException>(() => RfcClient().CreateClientFinalMessage("garbage"));
}
