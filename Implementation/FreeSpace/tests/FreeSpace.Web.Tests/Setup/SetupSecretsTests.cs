using System.Text.RegularExpressions;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;
using FreeSpace.Web.Setup;

namespace FreeSpace.Web.Tests.Setup;

/// <summary>Generated secrets: strong enough to resist guessing, and safe to paste into SQL and JSON without quoting.</summary>
public sealed class SetupSecretsTests
{
    [Fact] public void RandomToken_HasTheRequestedLength() => Assert.Equal(40, SetupSecrets.RandomToken(40).Length);

    [Fact] public void RandomToken_UsesOnlyLettersAndDigits() => Assert.True(Regex.IsMatch(SetupSecrets.RandomToken(200), "^[A-Za-z0-9]+$"));

    [Fact] public void RandomToken_TwoCallsDiffer() => Assert.True(SetupSecrets.RandomToken(32) != SetupSecrets.RandomToken(32));

    [Fact] public void RandomToken_ZeroLength_IsRejected() => Assert.Throws<ArgumentOutOfRangeException>(() => SetupSecrets.RandomToken(0));

    [Fact]
    public void AdminPassword_IsAcceptedByThePasswordPolicy()
    {
        for (int attempt = 0; attempt < 20; attempt++) Assert.NotNull(PasswordHash.Create(SetupSecrets.AdminPassword(), PasswordHash.MinimumIterations));
    }

    [Fact] public void AdminPassword_IsEasyToTypeOnAPhone() => Assert.True(Regex.IsMatch(SetupSecrets.AdminPassword(), "^[A-Za-z0-9-]+$"));

    [Fact] public void AdminPassword_ContainsUpperLowerAndDigitAlways()
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            string password = SetupSecrets.AdminPassword();
            Assert.True(password.Any(char.IsUpper) && password.Any(char.IsLower) && password.Any(char.IsDigit));
        }
    }

    [Fact] public void SigningKey_DecodesToAtLeastThirtyTwoBytes() => Assert.True(Convert.FromBase64String(SetupSecrets.SigningKey()).Length >= 32);

    [Fact] public void SigningKey_TwoCallsDiffer() => Assert.True(SetupSecrets.SigningKey() != SetupSecrets.SigningKey());

    [Fact] public void RandomToken_NeverUsesLookAlikeCharacters() => Assert.True(!SetupSecrets.RandomToken(2000).Any(character => "0O1lI".Contains(character)));

    [Fact] public void AdminPassword_HasTwentyCharacters() => Assert.Equal(20, SetupSecrets.AdminPassword().Length);

    [Fact] public void AdminPassword_TwoCallsDiffer() => Assert.True(SetupSecrets.AdminPassword() != SetupSecrets.AdminPassword());

    [Fact] public void SigningKey_IsExactlyFortyEightBytes() => Assert.Equal(48, Convert.FromBase64String(SetupSecrets.SigningKey()).Length);

    [Fact] public void SigningKey_IsNeverBlank() => Assert.False(string.IsNullOrWhiteSpace(SetupSecrets.SigningKey()));

    [Fact] public void SigningKey_SurvivesAJsonRoundTrip() => Assert.Equal(SetupSecrets.SigningKey().Length, System.Text.Json.JsonSerializer.Deserialize<string>(System.Text.Json.JsonSerializer.Serialize(SetupSecrets.SigningKey()))!.Length);
}
