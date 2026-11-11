using System.Security.Cryptography;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;
using FreeSpace.Web.Configuration;

namespace FreeSpace.Web.Tests.Configuration;

internal static class Settings
{
    public static string Key(int bytes = 48) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes));

    public static FreeSpaceSettings Valid(Func<FreeSpaceSettings, FreeSpaceSettings>? change = null)
    {
        FreeSpaceSettings baseline = new() { ConnectionString = "Host=db;Database=freespace;Username=app;Password=x", PublicBaseUrl = "https://freespace.college.edu", SessionSigningKey = Key() };
        return change is null ? baseline : change(baseline);
    }

    /// <summary>Runs Validate and returns the offending setting's name, or null when the settings are accepted.</summary>
    public static string? Rejected(FreeSpaceSettings settings, bool isDevelopment = false)
    {
        try { settings.Validate(isDevelopment); return null; }
        catch (DomainValidationException error) { return error.ParameterName; }
    }
}

public sealed class SettingsRequiredValueTests
{
    [Fact]
    public void Validate_CompleteProductionSettings_ReturnsTheDecodedSigningKey()
    {
        byte[] expected = RandomNumberGenerator.GetBytes(48);
        Assert.Equal(48, Settings.Valid().Validate(false).Length);       // sanity: the defaults are acceptable
        FreeSpaceSettings withKey = new() { ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu", SessionSigningKey = Convert.ToBase64String(expected) };
        Assert.Equal(expected, withKey.Validate(false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_MissingConnectionString_NamesTheSetting(string? value)
        => Assert.Equal("ConnectionString", Settings.Rejected(Settings.Valid(settings => new FreeSpaceSettings { ConnectionString = value, PublicBaseUrl = settings.PublicBaseUrl, SessionSigningKey = settings.SessionSigningKey })));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_MissingPublicBaseUrl_NamesTheSetting(string? value)
        => Assert.Equal("PublicBaseUrl", Settings.Rejected(Settings.Valid(settings => new FreeSpaceSettings { ConnectionString = settings.ConnectionString, PublicBaseUrl = value, SessionSigningKey = settings.SessionSigningKey })));

    [Fact]
    public void Validate_MessageNamesTheConfigurationKeySoTheOperatorCanFindIt()
    {
        DomainValidationException error = Assert.Throws<DomainValidationException>(() => new FreeSpaceSettings { PublicBaseUrl = "https://x.edu", SessionSigningKey = Settings.Key() }.Validate(false));
        Assert.Contains("FreeSpace:ConnectionString", error.Message);
    }
}

public sealed class SettingsFormatTests
{
    [Theory]
    [InlineData("freespace.college.edu")]
    [InlineData("ftp://freespace.college.edu")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://freespace.college.edu/?campus=1")]
    [InlineData("https://user:secret@freespace.college.edu")]
    public void Format_UnusablePublicBaseUrl_IsRejectedAtStartup(string value)
        => Assert.Equal("PublicBaseUrl", Settings.Rejected(Settings.Valid(settings => new FreeSpaceSettings { ConnectionString = settings.ConnectionString, PublicBaseUrl = value, SessionSigningKey = settings.SessionSigningKey })));

    [Theory]
    [InlineData("https://freespace.college.edu")]
    [InlineData("https://freespace.college.edu/")]
    [InlineData("http://localhost:5080")]
    public void Format_UsablePublicBaseUrl_IsAccepted(string value)
        => Assert.Null(Settings.Rejected(Settings.Valid(settings => new FreeSpaceSettings { ConnectionString = settings.ConnectionString, PublicBaseUrl = value, SessionSigningKey = settings.SessionSigningKey })));
}

public sealed class SettingsTimeZoneTests
{
    private static string? RejectedZone(string zone)
        => Settings.Rejected(Settings.Valid(settings => new FreeSpaceSettings { ConnectionString = settings.ConnectionString, PublicBaseUrl = settings.PublicBaseUrl, SessionSigningKey = settings.SessionSigningKey, TimeZoneId = zone }));

    [Theory]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("Cairo")]
    [InlineData("")]
    [InlineData("UTC+2")]
    public void TimeZone_Unknown_IsRejectedAtStartupNotOnTheFirstReport(string zone) => Assert.Equal("TimeZoneId", RejectedZone(zone));

    [Theory]
    [InlineData("Africa/Cairo")]
    [InlineData("UTC")]
    [InlineData("Europe/London")]
    public void TimeZone_Known_IsAccepted(string zone) => Assert.Null(RejectedZone(zone));
}

public sealed class SettingsSigningKeyTests
{
    [Fact]
    public void SigningKey_MissingInProduction_IsRefused()
        => Assert.Equal("SessionSigningKey", Settings.Rejected(new FreeSpaceSettings { ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu" }));

    [Fact]
    public void SigningKey_MissingInDevelopment_GeneratesASixtyFourByteRandomKey()
        => Assert.Equal(64, new FreeSpaceSettings { ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu" }.Validate(true).Length);

    [Fact]
    public void SigningKey_GeneratedInDevelopment_DiffersBetweenCalls()
    {
        FreeSpaceSettings settings = new() { ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu" };
        Assert.NotEqual(settings.Validate(true), settings.Validate(true));
    }

    [Theory]
    [InlineData("this is not base64!!")]
    [InlineData("abc")]
    public void SigningKey_NotBase64_IsRefused(string value)
        => Assert.Equal("SessionSigningKey", Settings.Rejected(Settings.Valid(settings => new FreeSpaceSettings { ConnectionString = settings.ConnectionString, PublicBaseUrl = settings.PublicBaseUrl, SessionSigningKey = value })));

    [Theory]
    [InlineData(31, false)]
    [InlineData(32, true)]
    [InlineData(1, false)]
    public void SigningKey_Length_MustBeAtLeastThirtyTwoBytes(int bytes, bool accepted)
        => Assert.Equal(accepted, Settings.Rejected(Settings.Valid(settings => new FreeSpaceSettings { ConnectionString = settings.ConnectionString, PublicBaseUrl = settings.PublicBaseUrl, SessionSigningKey = Settings.Key(bytes) })) is null);

    [Fact]
    public void SigningKey_SurroundingWhitespace_IsTrimmed()
    {
        byte[] key = RandomNumberGenerator.GetBytes(40);
        FreeSpaceSettings settings = new() { ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu", SessionSigningKey = $"  {Convert.ToBase64String(key)}\n" };
        Assert.Equal(key, settings.Validate(false));
    }
}

public sealed class SettingsRangeTests
{
    private static FreeSpaceSettings With(int sessionHours = 8, int iterations = PasswordHash.DefaultIterations, int interval = 30, int login = 20, int api = 600, int streams = 500)
        => new() { ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu", SessionSigningKey = Settings.Key(), SessionHours = sessionHours, PasswordIterations = iterations, AutoCheckoutIntervalSeconds = interval, LoginRequestsPerMinute = login, ApiRequestsPerMinute = api, MaximumLiveStreams = streams };

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(24, true)]
    [InlineData(25, false)]
    public void SessionHours_Boundaries(int hours, bool accepted) => Assert.Equal(accepted, Settings.Rejected(With(sessionHours: hours)) is null);

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(30, true)]
    [InlineData(3600, true)]
    [InlineData(3601, false)]
    public void AutoCheckoutInterval_Boundaries(int seconds, bool accepted) => Assert.Equal(accepted, Settings.Rejected(With(interval: seconds)) is null);

    [Theory]
    [InlineData(0, false)]
    [InlineData(PasswordHash.MinimumIterations - 1, false)]
    [InlineData(PasswordHash.MinimumIterations, true)]
    [InlineData(210_000, true)]
    [InlineData(int.MinValue, false)]
    public void PasswordIterations_Boundaries(int iterations, bool accepted) => Assert.Equal(accepted, Settings.Rejected(With(iterations: iterations)) is null);

    // OWASP A04: the shipped default must be the OWASP figure for PBKDF2-HMAC-SHA256 (600 000), which is what the domain uses; 210 000 is the SHA-512 figure.
    [Fact] public void PasswordIterations_DefaultMatchesTheDomainDefault() => Assert.Equal(PasswordHash.DefaultIterations, new FreeSpaceSettings().PasswordIterations);

    [Fact] public void PasswordIterations_DefaultIsAtLeastTheOwaspRecommendationForSha256() => Assert.True(new FreeSpaceSettings().PasswordIterations >= 600_000);

    [Fact] public void PasswordIterations_ADeploymentThatSetsNothingHashesWithTheStrongDefault()
        => Assert.Equal(PasswordHash.DefaultIterations, PasswordHash.Create("Some-Password-1", new FreeSpaceSettings().PasswordIterations).Iterations);

    [Theory]
    [InlineData(0, 600, 500, false)]
    [InlineData(20, 0, 500, false)]
    [InlineData(20, 600, 0, false)]
    [InlineData(1, 1, 1, true)]
    [InlineData(-5, 600, 500, false)]
    public void RateLimits_MustAllBeAtLeastOne(int login, int api, int streams, bool accepted) => Assert.Equal(accepted, Settings.Rejected(With(login: login, api: api, streams: streams)) is null);

    [Theory]
    [InlineData("admin", null, false)]
    [InlineData(null, "Long-Enough-1", false)]
    [InlineData("admin", "Long-Enough-1", true)]
    [InlineData(null, null, true)]
    [InlineData("", "", true)]
    public void Bootstrap_NeedsBothCredentialsOrNeither(string? username, string? password, bool accepted)
    {
        FreeSpaceSettings settings = new()
        {
            ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu", SessionSigningKey = Settings.Key(),
            Bootstrap = new FreeSpaceSettings.BootstrapSettings { AdminUsername = username, AdminPassword = password },
        };
        Assert.Equal(accepted, Settings.Rejected(settings) is null);
    }
}

public sealed class SettingsLiveStreamTests
{
    private static FreeSpaceSettings With(int recheck) => new() { ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu", SessionSigningKey = Settings.Key(), LiveStreamRecheckSeconds = recheck };

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(15, true)]
    [InlineData(300, true)]
    [InlineData(301, false)]
    public void LiveStreamRecheckSeconds_Boundaries(int seconds, bool accepted) => Assert.Equal(accepted, Settings.Rejected(With(seconds)) is null);

    [Fact] public void LiveStreamRecheckSeconds_DefaultIsFifteenSeconds() => Assert.Equal(15, new FreeSpaceSettings().LiveStreamRecheckSeconds);

    [Fact] public void LiveStreamRecheckSeconds_NamesTheSettingInTheError() => Assert.Contains("LiveStreamRecheckSeconds", Settings.Rejected(With(0))!);
}

public sealed class SettingsAccountLockoutTests
{
    private static FreeSpaceSettings With(int failures) => new() { ConnectionString = "Host=db", PublicBaseUrl = "https://x.edu", SessionSigningKey = Settings.Key(), AccountLockoutFailures = failures };

    [Theory]
    [InlineData(int.MinValue, false)]
    [InlineData(0, false)]
    [InlineData(9, false)]
    [InlineData(10, true)]
    [InlineData(50, true)]
    [InlineData(10_000, true)]
    [InlineData(10_001, false)]
    public void AccountLockoutFailures_Boundaries(int failures, bool accepted) => Assert.Equal(accepted, Settings.Rejected(With(failures)) is null);

    [Fact] public void AccountLockoutFailures_DefaultIsFifty() => Assert.Equal(50, new FreeSpaceSettings().AccountLockoutFailures);

    [Fact] public void AccountLockoutFailures_NamesTheSettingInTheError() => Assert.Contains("AccountLockoutFailures", Settings.Rejected(With(3))!);

    [Fact] public void AccountLockoutFailures_DefaultIsFarAboveThePerClientLimitOfFive() => Assert.True(new FreeSpaceSettings().AccountLockoutFailures >= 10 * 5);
}

/// <summary>F-07 (OWASP A02): outside Development the site must name the hostnames it answers to; "*" or nothing leaves it open to Host-header attacks.</summary>
public sealed class SettingsAllowedHostsTests
{
    private static string? Rejected(string? allowedHosts, bool isDevelopment = false)
    {
        try { FreeSpaceSettings.ValidateAllowedHosts(allowedHosts, isDevelopment); return null; }
        catch (DomainValidationException error) { return error.ParameterName; }
    }

    [Theory]
    [InlineData("*", "AllowedHosts")]
    [InlineData(" * ", "AllowedHosts")]
    [InlineData("", "AllowedHosts")]
    [InlineData(null, "AllowedHosts")]
    [InlineData("freespace.college.edu;*", "AllowedHosts")]
    [InlineData("freespace.college.edu", null)]
    [InlineData("*.college.edu", null)]
    public void AllowedHosts_InProduction_NeedsExplicitNames(string? allowedHosts, string? rejectedSetting) => Assert.Equal(rejectedSetting, Rejected(allowedHosts));

    [Fact] public void AllowedHosts_InDevelopment_MayStayOpen() => Assert.Null(Rejected("*", isDevelopment: true));

    [Fact] public void AllowedHosts_InDevelopment_MayBeMissing() => Assert.Null(Rejected(null, isDevelopment: true));

    [Fact]
    public void AllowedHosts_RefusalExplainsHowToFixIt()
    {
        DomainValidationException error = Assert.Throws<DomainValidationException>(() => FreeSpaceSettings.ValidateAllowedHosts("*", false));
        Assert.Contains("AllowedHosts", error.Message);
        Assert.Contains("freespace.college.edu", error.Message);
    }
}
