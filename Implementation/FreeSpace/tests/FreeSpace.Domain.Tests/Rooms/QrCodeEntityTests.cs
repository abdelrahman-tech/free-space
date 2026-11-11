using System.Xml;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class QrCodeEntityTests
{
    private static readonly Guid RoomId = Guid.CreateVersion7();
    private const string BaseUrl = "https://freespace.example.edu";
    private static readonly string ValidToken = TestData.Repeat('A', 43);

    private static QRCode Build(string? token = null, string? payload = null, Guid? id = null, Guid? roomId = null, bool active = true)
        => new(id ?? Guid.CreateVersion7(), roomId ?? RoomId, token ?? ValidToken, payload ?? $"{BaseUrl}/scan.html?t={token ?? ValidToken}", TestData.Now, active);

    private static QRCode Generated(string baseUrl = BaseUrl) => QRCode.Generate(RoomId, baseUrl, TestData.Now);

    // ---- Constructor -----------------------------------------------------------------------------------------------
    [Fact] public void Constructor_StoresAllValues() { QRCode code = Build(); Assert.Equal((RoomId, ValidToken, true, TestData.Now), (code.RoomId, code.Token, code.IsActive, code.GeneratedAt)); }
    [Fact] public void Constructor_RejectsEmptyIdentifiers() { Assert.Equal("id", TestData.ValidationParameter(() => Build(id: Guid.Empty))); Assert.Equal("roomId", TestData.ValidationParameter(() => Build(roomId: Guid.Empty))); }
    [Fact] public void Constructor_RejectsAFifteenCharacterToken() => Assert.Equal("token", TestData.ValidationParameter(() => Build(token: TestData.Repeat('A', 15))));
    [Fact] public void Constructor_AcceptsTokensOfSixteenAndSixtyFourCharacters() { Assert.Equal(16, Build(token: TestData.Repeat('A', 16)).Token.Length); Assert.Equal(64, Build(token: TestData.Repeat('A', 64)).Token.Length); }
    [Fact] public void Constructor_RejectsASixtyFiveCharacterToken() => Assert.Equal("token", TestData.ValidationParameter(() => Build(token: TestData.Repeat('A', 65))));
    [Theory]
    [InlineData("+")]
    [InlineData("/")]
    [InlineData("=")]
    public void Constructor_RejectsNonUrlSafeBase64Characters(string badCharacter) => Assert.Equal("token", TestData.ValidationParameter(() => Build(token: TestData.Repeat('A', 20) + badCharacter)));
    [Fact] public void Constructor_RejectsABlankPayload() => Assert.Equal("payload", TestData.ValidationParameter(() => Build(payload: "  ")));
    [Fact] public void Constructor_RejectsAPayloadOver500Characters() => Assert.Equal("payload", TestData.ValidationParameter(() => Build(payload: TestData.Repeat('p', 501))));

    // ---- Generate --------------------------------------------------------------------------------------------------
    [Fact] public void Generate_ProducesA43CharacterToken() => Assert.Equal(43, Generated().Token.Length);
    [Fact] public void Generate_TokenUsesOnlyUrlSafeCharacters() => Assert.True(System.Text.RegularExpressions.Regex.IsMatch(Generated().Token, "^[A-Za-z0-9_-]{43}$"));
    [Fact] public void Generate_PayloadPointsAtTheScanPageWithTheToken() { QRCode code = Generated(); Assert.Equal($"{BaseUrl}/scan.html?t={code.Token}", code.Payload); }
    [Fact] public void Generate_StartsActive() => Assert.True(Generated().IsActive);
    [Fact] public void Generate_BindsTheCodeToTheRoom() => Assert.Equal(RoomId, Generated().RoomId);
    [Fact] public void Generate_ProducesADifferentTokenEveryTime() => Assert.NotEqual(Generated().Token, Generated().Token);
    [Fact] public void Generate_StampsTheGenerationTime() => Assert.Equal(TestData.Now, Generated().GeneratedAt);
    [Fact] public void Generate_RejectsAnEmptyRoomId() => Assert.Equal("roomId", TestData.ValidationParameter(() => QRCode.Generate(Guid.Empty, BaseUrl, TestData.Now)));
    [Fact] public void Generate_ProducesNoDuplicateTokensInAThousandCodes() => Assert.Equal(1000, Enumerable.Range(0, 1000).Select(_ => Generated().Token).Distinct().Count());

    // ---- Generate (base URL rules) ---------------------------------------------------------------------------------
    [Fact] public void BaseUrlAccepted_AcceptsHttps() => TestData.AssertStartsWith("https://", Generated("https://freespace.example.edu").Payload);
    [Fact] public void BaseUrlAccepted_AcceptsHttpForLocalNetworks() => TestData.AssertStartsWith("http://192.168.1.20:5000/scan.html", Generated("http://192.168.1.20:5000").Payload);
    [Fact] public void BaseUrlAccepted_TrailingSlashIsNotDoubled() => TestData.AssertStartsWith("https://freespace.example.edu/scan.html", Generated("https://freespace.example.edu/").Payload);
    [Fact] public void BaseUrlAccepted_KeepsAPathPrefix() => TestData.AssertStartsWith("https://example.edu/free-space/scan.html", Generated("https://example.edu/free-space/").Payload);
    [Fact] public void BaseUrlAccepted_NormalisesSchemeAndHostCase() => TestData.AssertStartsWith("https://example.edu/scan.html", Generated("HTTPS://Example.EDU").Payload);
    [Fact] public void BaseUrlAccepted_TrimsSurroundingWhitespace() => TestData.AssertStartsWith("https://example.edu/scan.html", Generated("  https://example.edu  ").Payload);
    [Theory]
    [InlineData("ftp://example.edu")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/relative/path")]
    [InlineData("")]
    [InlineData("https://example.edu?x=1")]
    [InlineData("https://example.edu#frag")]
    public void BaseUrlRejected_UnsafeOrMalformedValues(string baseUrl) => Assert.Equal("baseUrl", TestData.ValidationParameter(() => Generated(baseUrl)));
    [Fact] public void BaseUrlRejected_EmbeddedCredentialsThatWouldBePrintedInTheQrCode() => Assert.Equal("baseUrl", TestData.ValidationParameter(() => Generated("https://admin:secret@example.edu")));

    // ---- Regenerate ------------------------------------------------------------------------------------------------
    [Fact] public void Regenerate_ReplacesTheToken() { QRCode code = Generated(); string before = code.Token; code.Regenerate(BaseUrl, TestData.Now.AddDays(1)); Assert.NotEqual(before, code.Token); }
    [Fact] public void Regenerate_UpdatesThePayloadToTheNewToken() { QRCode code = Generated(); code.Regenerate(BaseUrl, TestData.Now); Assert.Equal($"{BaseUrl}/scan.html?t={code.Token}", code.Payload); }
    [Fact] public void Regenerate_ReactivatesADeactivatedCode() { QRCode code = Generated(); code.Deactivate(); code.Regenerate(BaseUrl, TestData.Now); Assert.True(code.IsActive); }
    [Fact] public void Regenerate_StampsTheNewTime() { QRCode code = Generated(); code.Regenerate(BaseUrl, TestData.Now.AddDays(2)); Assert.Equal(TestData.Now.AddDays(2), code.GeneratedAt); }
    [Fact] public void Regenerate_InvalidBaseUrlChangesNothing() { QRCode code = Generated(); string token = code.Token; try { code.Regenerate("not a url", TestData.Now.AddDays(1)); } catch (DomainValidationException) { } Assert.Equal((token, TestData.Now), (code.Token, code.GeneratedAt)); }
    [Fact] public void Regenerate_KeepsIdentityAndRoom() { QRCode code = Generated(); Guid id = code.Id; code.Regenerate(BaseUrl, TestData.Now); Assert.Equal((id, RoomId), (code.Id, code.RoomId)); }
    [Fact] public void Regenerate_InvalidatesTheOldPrintedToken() { QRCode code = Generated(); string oldToken = code.Token; code.Regenerate(BaseUrl, TestData.Now); Assert.False(code.Matches(oldToken)); }

    // ---- Deactivate ------------------------------------------------------------------------------------------------
    [Fact] public void Deactivate_MarksTheCodeInactive() { QRCode code = Generated(); code.Deactivate(); Assert.False(code.IsActive); }
    [Fact] public void Deactivate_IsIdempotent() { QRCode code = Generated(); code.Deactivate(); code.Deactivate(); Assert.False(code.IsActive); }
    [Fact] public void Deactivate_StopsTheCodeFromMatching() { QRCode code = Generated(); code.Deactivate(); Assert.False(code.Matches(code.Token)); }
    [Fact] public void Deactivate_KeepsTheTokenForAudit() { QRCode code = Generated(); string token = code.Token; code.Deactivate(); Assert.Equal(token, code.Token); }
    [Fact] public void Deactivate_CanBeUndoneByRegenerating() { QRCode code = Generated(); code.Deactivate(); code.Regenerate(BaseUrl, TestData.Now); Assert.True(code.Matches(code.Token)); }

    // ---- Matches ---------------------------------------------------------------------------------------------------
    [Fact] public void Matches_AcceptsTheCurrentToken() { QRCode code = Generated(); Assert.True(code.Matches(code.Token)); }
    [Fact] public void Matches_RejectsAWrongToken() => Assert.False(Generated().Matches(TestData.Repeat('B', 43)));
    [Fact] public void Matches_RejectsNull() => Assert.False(Generated().Matches(null));
    [Fact] public void Matches_RejectsAnEmptyString() => Assert.False(Generated().Matches(""));
    [Fact] public void Matches_IsCaseSensitive() { QRCode code = Build(token: "AbCdEfGhIjKlMnOpQrSt"); Assert.False(code.Matches("abcdefghijklmnopqrst")); }
    [Fact] public void Matches_DoesNotTrimTheScannedToken() { QRCode code = Generated(); Assert.False(code.Matches(" " + code.Token)); }
    [Fact] public void Matches_RejectsAPrefixOfTheToken() { QRCode code = Generated(); Assert.False(code.Matches(code.Token[..^1])); }
    [Fact] public void Matches_RejectsTheTokenWithAnExtraCharacter() { QRCode code = Generated(); Assert.False(code.Matches(code.Token + "A")); }
    [Fact] public void Matches_RejectsEverythingWhenInactive() { QRCode code = Build(active: false); Assert.False(code.Matches(code.Token)); }
    [Fact] public void Matches_RejectsAnUnrelatedUnicodeString() => Assert.False(Generated().Matches("مرحبا"));

    // ---- ToImage ---------------------------------------------------------------------------------------------------
    [Fact] public void ToImage_ReturnsAnSvgDocument() => TestData.AssertStartsWith("<svg ", Generated().ToImage());
    [Fact] public void ToImage_IsWellFormedXml() { XmlDocument document = new(); document.LoadXml(Generated().ToImage()); Assert.Equal("svg", document.DocumentElement!.LocalName); }
    [Fact] public void ToImage_IsDeterministicForTheSamePayload() { QRCode code = Generated(); Assert.Equal(code.ToImage(), code.ToImage()); }
    [Fact] public void ToImage_DiffersBetweenCodes() => Assert.NotEqual(Generated().ToImage(), Generated().ToImage());
    [Fact] public void ToImage_ChangesAfterRegeneration() { QRCode code = Generated(); string before = code.ToImage(); code.Regenerate(BaseUrl, TestData.Now); Assert.NotEqual(before, code.ToImage()); }
    [Fact] public void ToImage_DoesNotLeakTheTokenAsReadableText() { QRCode code = Generated(); TestData.AssertDoesNotContainText(code.Token, code.ToImage()); }
    [Fact] public void ToImage_IsSmallEnoughToInlineInAPage() => Assert.True(Generated().ToImage().Length < 20_000);
}
