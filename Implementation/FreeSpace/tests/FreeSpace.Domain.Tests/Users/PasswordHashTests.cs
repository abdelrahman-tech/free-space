using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class PasswordHashTests
{
    private const int Fast = PasswordHash.MinimumIterations;
    private static string ValidStoredValue() => TestData.SharedPasswordHash.ToStorageString();

    // ---- Create ----------------------------------------------------------------------------------------------------
    [Fact] public void Create_ProducesHashThatVerifiesTheOriginalPassword() => Assert.True(PasswordHash.Create("hunter2-hunter2", Fast).Verify("hunter2-hunter2"));
    [Fact] public void Create_AcceptsMinimumLengthPassword() => Assert.True(PasswordHash.Create("12345678", Fast).Verify("12345678"));
    [Fact] public void Create_AcceptsMaximumLengthPassword() => Assert.True(PasswordHash.Create(TestData.Repeat('p', 128), Fast).Verify(TestData.Repeat('p', 128)));
    [Fact] public void Create_RejectsPasswordOneShorterThanMinimum() => Assert.Equal("plainPassword", TestData.ValidationParameter(() => PasswordHash.Create("1234567", Fast)));
    [Fact] public void Create_RejectsPasswordOneLongerThanMaximum() => Assert.Equal("plainPassword", TestData.ValidationParameter(() => PasswordHash.Create(TestData.Repeat('p', 129), Fast)));
    [Fact] public void Create_RejectsNullPassword() => Assert.Equal("plainPassword", TestData.ValidationParameter(() => PasswordHash.Create(null!, Fast)));
    [Fact] public void Create_RejectsIterationsBelowMinimum() => Assert.Equal("iterations", TestData.ValidationParameter(() => PasswordHash.Create("long-enough-pw", PasswordHash.MinimumIterations - 1)));
    [Fact] public void Create_AcceptsMinimumIterations() => Assert.Equal(PasswordHash.MinimumIterations, PasswordHash.Create("long-enough-pw", PasswordHash.MinimumIterations).Iterations);
    [Fact]
    public void Create_UsesAFreshSaltEveryTime()
    {
        string first = PasswordHash.Create("same-password", Fast).ToStorageString();
        string second = PasswordHash.Create("same-password", Fast).ToStorageString();
        Assert.NotEqual(first, second);
    }
    [Fact] public void Create_RejectsPasswordMadeOnlyOfSpaces() => Assert.Equal("plainPassword", TestData.ValidationParameter(() => PasswordHash.Create("        ", Fast)));

    // ---- Verify ----------------------------------------------------------------------------------------------------
    [Fact] public void Verify_AcceptsTheCorrectPassword() => Assert.True(TestData.SharedPasswordHash.Verify(TestData.ValidPassword));
    [Fact] public void Verify_RejectsAWrongPassword() => Assert.False(TestData.SharedPasswordHash.Verify("Wrong-Horse-7"));
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Verify_RejectsNullOrEmptyWithoutThrowing(string? candidate) => Assert.False(TestData.SharedPasswordHash.Verify(candidate));
    [Fact] public void Verify_RejectsCandidateLongerThanMaximumWithoutHashingIt() => Assert.False(TestData.SharedPasswordHash.Verify(TestData.Repeat('x', 129)));
    [Fact] public void Verify_IsCaseSensitive() => Assert.False(TestData.SharedPasswordHash.Verify(TestData.ValidPassword.ToLowerInvariant()));
    [Fact] public void Verify_TreatsComposedAndDecomposedUnicodeAsTheSamePassword()
    {
        PasswordHash hash = PasswordHash.Create("café-password", Fast);       // é as one code point
        Assert.True(hash.Verify("café-password"));                            // e + combining acute accent
    }
    [Fact] public void Verify_SurvivesAStorageRoundTrip() => Assert.True(PasswordHash.Parse(TestData.SharedPasswordHash.ToStorageString()).Verify(TestData.ValidPassword));
    [Fact] public void Verify_TreatsLeadingAndTrailingSpacesAsSignificant()
    {
        PasswordHash hash = PasswordHash.Create("  spaced pass  ", Fast);
        Assert.False(hash.Verify("spaced pass"));
    }
    [Fact] public void Verify_RejectsAMegabyteCandidateQuickly()
    {
        DateTime started = DateTime.UtcNow;
        Assert.False(TestData.SharedPasswordHash.Verify(TestData.Repeat('a', 1_000_000)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1));
    }

    // ---- IsUnicodeNormalizationAvailable ---------------------------------------------------------------------------
    [Fact] public void IsUnicodeNormalizationAvailable_IsTrueWhenIcuIsPresent() => Assert.True(PasswordHash.IsUnicodeNormalizationAvailable);
    [Fact] public void IsUnicodeNormalizationAvailable_AgreesWithAnActualNormalization() => Assert.Equal(PasswordHash.IsUnicodeNormalizationAvailable, "e\u0301".Normalize(System.Text.NormalizationForm.FormC) == "\u00E9");
    [Fact] public void IsUnicodeNormalizationAvailable_MatchesTheGlobalizationSwitch() { AppContext.TryGetSwitch("System.Globalization.Invariant", out bool invariant); Assert.Equal(!invariant, PasswordHash.IsUnicodeNormalizationAvailable); }
    [Fact] public void IsUnicodeNormalizationAvailable_IsStableAcrossReads() => Assert.Equal(PasswordHash.IsUnicodeNormalizationAvailable, PasswordHash.IsUnicodeNormalizationAvailable);
    [Fact] public void IsUnicodeNormalizationAvailable_ExplainsComposedPasswordEquality() => Assert.Equal(PasswordHash.IsUnicodeNormalizationAvailable, PasswordHash.Create("caf\u00E9-password", PasswordHash.MinimumIterations).Verify("cafe\u0301-password"));

    // ---- NeedsRehash -----------------------------------------------------------------------------------------------
    [Fact] public void NeedsRehash_IsTrueWhenTargetIsHigher() => Assert.True(TestData.SharedPasswordHash.NeedsRehash(Fast + 1));
    [Fact] public void NeedsRehash_IsFalseWhenTargetEqualsStoredIterations() => Assert.False(TestData.SharedPasswordHash.NeedsRehash(Fast));
    [Fact] public void NeedsRehash_IsFalseWhenTargetIsLower() => Assert.False(TestData.SharedPasswordHash.NeedsRehash(Fast - 1));
    [Fact] public void NeedsRehash_IsTrueForTheDefaultTargetOfAWeakHash() => Assert.True(TestData.SharedPasswordHash.NeedsRehash());
    [Fact] public void NeedsRehash_IsTrueForIntMaxValueTarget() => Assert.True(TestData.SharedPasswordHash.NeedsRehash(int.MaxValue));
    [Fact] public void NeedsRehash_IsFalseForZeroOrNegativeTarget() => Assert.False(TestData.SharedPasswordHash.NeedsRehash(-5));

    // ---- ToStorageString -------------------------------------------------------------------------------------------
    [Fact] public void ToStorageString_HasFourDollarSeparatedParts() => Assert.Equal(4, ValidStoredValue().Split('$').Length);
    [Fact] public void ToStorageString_StartsWithSchemeName() => Assert.True(ValidStoredValue().StartsWith("PBKDF2-SHA256$", StringComparison.Ordinal));
    [Fact] public void ToStorageString_ContainsIterationCount() => Assert.Equal("1000", ValidStoredValue().Split('$')[1]);
    [Fact] public void ToStorageString_EncodesA16ByteSaltAnd32ByteHash()
    {
        string[] parts = ValidStoredValue().Split('$');
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length);
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length);
    }
    [Fact] public void ToStorageString_NeverContainsThePlainPassword() => Assert.False(ValidStoredValue().Contains(TestData.ValidPassword, StringComparison.Ordinal));
    [Fact] public void ToStorageString_IsStableAcrossCalls() => Assert.Equal(ValidStoredValue(), ValidStoredValue());

    // ---- TryParse --------------------------------------------------------------------------------------------------
    private static void AssertRejected(string? stored)
    {
        Assert.False(PasswordHash.TryParse(stored, out PasswordHash? parsed));
        Assert.Null(parsed);
    }

    [Fact] public void TryParse_AcceptsAWellFormedValue() { Assert.True(PasswordHash.TryParse(ValidStoredValue(), out PasswordHash? parsed)); Assert.Equal(ValidStoredValue(), parsed!.ToStorageString()); }
    [Fact] public void TryParse_RejectsNull() => AssertRejected(null);
    [Fact] public void TryParse_RejectsEmpty() => AssertRejected("");
    [Fact] public void TryParse_RejectsUnknownScheme() => AssertRejected(ValidStoredValue().Replace("PBKDF2-SHA256", "MD5", StringComparison.Ordinal));
    [Fact] public void TryParse_RejectsThreeParts() => AssertRejected("PBKDF2-SHA256$1000$AAAA");
    [Fact] public void TryParse_RejectsFiveParts() => AssertRejected(ValidStoredValue() + "$extra");
    [Fact] public void TryParse_RejectsNonNumericIterations() => AssertRejected(ValidStoredValue().Replace("$1000$", "$abc$", StringComparison.Ordinal));
    [Fact] public void TryParse_RejectsIterationsBelowMinimum() => AssertRejected(ValidStoredValue().Replace("$1000$", "$999$", StringComparison.Ordinal));
    [Fact] public void TryParse_RejectsSignedIterations() => AssertRejected(ValidStoredValue().Replace("$1000$", "$+1000$", StringComparison.Ordinal));
    [Fact] public void TryParse_RejectsAShortSalt() => AssertRejected($"PBKDF2-SHA256$1000${Convert.ToBase64String(new byte[8])}${Convert.ToBase64String(new byte[32])}");

    // ---- Parse -----------------------------------------------------------------------------------------------------
    [Fact] public void Parse_ReturnsTheStoredHash() => Assert.Equal(ValidStoredValue(), PasswordHash.Parse(ValidStoredValue()).ToStorageString());
    [Fact] public void Parse_ThrowsForNull() => Assert.Equal("storedValue", TestData.ValidationParameter(() => PasswordHash.Parse(null)));
    [Fact] public void Parse_ThrowsForGarbage() => Assert.Equal("storedValue", TestData.ValidationParameter(() => PasswordHash.Parse("not a hash")));
    [Fact] public void Parse_ThrowsForInvalidBase64() => Assert.Equal("storedValue", TestData.ValidationParameter(() => PasswordHash.Parse("PBKDF2-SHA256$1000$@@@@$@@@@")));
    [Fact] public void Parse_PreservesIterationCount() => Assert.Equal(Fast, PasswordHash.Parse(ValidStoredValue()).Iterations);
}
