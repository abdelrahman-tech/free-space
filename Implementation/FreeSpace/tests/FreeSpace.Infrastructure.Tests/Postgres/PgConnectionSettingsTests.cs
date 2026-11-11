using FreeSpace.Domain.Common;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgConnectionSettingsRequiredOptionTests
{
    private const string Minimal = "Host=db.example;Database=freespace;Username=app;Password=secret";

    [Fact]
    public void Parse_MinimalString_AppliesTheDocumentedDefaults()
    {
        PgConnectionSettings settings = PgConnectionSettings.Parse(Minimal);
        Assert.Equal("db.example", settings.Host);
        Assert.Equal(5432, settings.Port);
        Assert.Equal(PgSslMode.Require, settings.SslMode);   // a remote host is encrypted unless the operator explicitly says otherwise (OWASP A02/A04)
        Assert.Equal(20, settings.MaximumPoolSize);
        Assert.Equal(TimeSpan.FromSeconds(15), settings.ConnectionTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.CommandTimeout);
        Assert.Equal("FreeSpace", settings.ApplicationName);
        Assert.Equal(100_000, settings.MaximumRows);
    }

    [Fact] public void Parse_Null_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(null));
    [Fact] public void Parse_EmptyString_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(string.Empty));
    [Fact] public void Parse_WhitespaceOnly_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse("   \t "));
    [Fact] public void Parse_OnlySemicolons_ThrowsBecauseNothingIsSet() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(";;;"));

    [Theory]
    [InlineData("Database=d;Username=u;Password=p", "Host")]
    [InlineData("Host=h;Username=u;Password=p", "Database")]
    [InlineData("Host=h;Database=d;Password=p", "Username")]
    [InlineData("Host=h;Database=d;Username=u", "Password")]
    public void Parse_MissingRequiredOption_NamesTheOption(string connectionString, string missing)
    {
        DomainValidationException error = Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(connectionString));
        Assert.Contains(missing, error.Message);
    }

    [Fact] public void Parse_EmptyRequiredValue_IsTreatedAsMissing() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse("Host=;Database=d;Username=u;Password=p"));
}

public sealed class PgConnectionSettingsSyntaxTests
{
    [Fact]
    public void Parse_KeyAliasesAndSpacing_AreNormalised()
    {
        PgConnectionSettings settings = PgConnectionSettings.Parse("Server=h; DbName=d; User Id=u; PWD=p; maximum_pool_size=3; Application Name=Probe");
        Assert.Equal("h", settings.Host);
        Assert.Equal("d", settings.Database);
        Assert.Equal("u", settings.Username);
        Assert.Equal("p", settings.Password);
        Assert.Equal(3, settings.MaximumPoolSize);
        Assert.Equal("Probe", settings.ApplicationName);
    }

    [Fact] public void Parse_QuotedValue_MayContainSemicolons() => Assert.Equal("pa;ss=word", PgConnectionSettings.Parse("Host=h;Database=d;Username=u;Password='pa;ss=word'").Password);
    [Fact] public void Parse_DoubledQuote_IsAnEscapedQuote() => Assert.Equal("it's", PgConnectionSettings.Parse("Host=h;Database=d;Username=u;Password='it''s'").Password);
    [Fact] public void Parse_DoubleQuotedValue_IsSupported() => Assert.Equal("a b", PgConnectionSettings.Parse("Host=h;Database=d;Username=u;Password=\"a b\"").Password);
    [Fact] public void Parse_UnclosedQuote_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse("Host=h;Database=d;Username=u;Password='abc"));
    [Fact] public void Parse_TextAfterAQuotedValue_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse("Host=h;Database=d;Username=u;Password='abc'xyz"));
    [Fact] public void Parse_OptionWithoutEquals_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse("Host=h;Database"));
    [Fact] public void Parse_EmptyOptionName_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse("=x;Host=h;Database=d;Username=u;Password=p"));
    [Fact] public void Parse_SameOptionTwiceThroughAnAlias_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse("Host=h;Server=g;Database=d;Username=u;Password=p"));
    [Fact] public void Parse_UnknownOption_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse("Host=h;Database=d;Username=u;Password=p;Pooling=false"));
}

public sealed class PgConnectionSettingsNumericOptionTests
{
    private const string Base = "Host=h;Database=d;Username=u;Password=p;";

    [Theory]
    [InlineData("1", 1)]
    [InlineData("5432", 5432)]
    [InlineData("65535", 65535)]
    public void Port_InsideTheValidRange_IsAccepted(string text, int expected) => Assert.Equal(expected, PgConnectionSettings.Parse(Base + "Port=" + text).Port);

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("12ab")]
    [InlineData("")]
    [InlineData("+5432")]
    public void Port_OutsideTheValidRangeOrMalformed_Throws(string text) => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + "Port=" + text));

    [Theory]
    [InlineData("0")]
    [InlineData("1001")]
    [InlineData("many")]
    public void Pool_SizeOutsideOneToAThousand_Throws(string text) => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + "Maximum Pool Size=" + text));

    [Fact] public void Pool_SizeOne_IsTheSmallestAccepted() => Assert.Equal(1, PgConnectionSettings.Parse(Base + "Maximum Pool Size=1").MaximumPoolSize);
    [Fact] public void Pool_SizeOneThousand_IsTheLargestAccepted() => Assert.Equal(1000, PgConnectionSettings.Parse(Base + "Maximum Pool Size=1000").MaximumPoolSize);

    [Fact] public void Timeouts_AreReadInSeconds()
    {
        PgConnectionSettings settings = PgConnectionSettings.Parse(Base + "Timeout=7;Command Timeout=90;Connection Idle Lifetime=60");
        Assert.Equal(TimeSpan.FromSeconds(7), settings.ConnectionTimeout);
        Assert.Equal(TimeSpan.FromSeconds(90), settings.CommandTimeout);
        Assert.Equal(TimeSpan.FromSeconds(60), settings.ConnectionIdleLifetime);
    }

    [Theory]
    [InlineData("Timeout=0")]
    [InlineData("Command Timeout=0")]
    [InlineData("Command Timeout=86401")]
    [InlineData("Connection Idle Lifetime=0")]
    public void Timeouts_OutOfRange_Throw(string option) => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + option));

    [Fact] public void Timeouts_NegativeValue_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + "Timeout=-5"));
    [Fact] public void Timeouts_FractionalValue_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + "Command Timeout=1.5"));
}

public sealed class PgConnectionSettingsFlagOptionTests
{
    private const string Base = "Host=h;Database=d;Username=u;Password=p;";

    [Theory]
    [InlineData("Disable", PgSslMode.Disable)]
    [InlineData("require", PgSslMode.Require)]
    [InlineData("REQUIRE", PgSslMode.Require)]
    public void Ssl_KnownModes_AreCaseInsensitive(string text, PgSslMode expected) => Assert.Equal(expected, PgConnectionSettings.Parse(Base + "Ssl Mode=" + text).SslMode);

    [Theory]
    [InlineData("prefer")]
    [InlineData("1")]
    [InlineData("")]
    public void Ssl_UnknownOrNumericMode_Throws(string text) => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + "Ssl Mode=" + text));

    [Theory]
    [InlineData("true", true)]
    [InlineData("YES", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("0", false)]
    public void Trust_BooleanSpellings_AreAccepted(string text, bool expected) => Assert.Equal(expected, PgConnectionSettings.Parse(Base + "Trust Server Certificate=" + text).TrustServerCertificate);

    [Fact] public void Trust_UnknownSpelling_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + "Trust Server Certificate=maybe"));
    [Fact] public void Trust_IsOffByDefault() => Assert.False(PgConnectionSettings.Parse(Base.TrimEnd(';')).TrustServerCertificate);

    [Fact] public void Application_NameLongerThanSixtyThreeCharacters_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + "Application Name=" + new string('a', 64)));
    [Fact] public void Application_NameOfSixtyThreeCharacters_IsAccepted() => Assert.Equal(63, PgConnectionSettings.Parse(Base + "Application Name=" + new string('a', 63)).ApplicationName.Length);
    [Fact] public void Application_EmptyNameFallsBackToTheDefault() => Assert.Equal("FreeSpace", PgConnectionSettings.Parse(Base + "Application Name=").ApplicationName);
    [Fact] public void Application_NameWithANulCharacter_Throws() => Assert.Throws<DomainValidationException>(() => PgConnectionSettings.Parse(Base + "Application Name=ab\0cd"));
    [Fact] public void Application_NameIsKeptVerbatim() => Assert.Equal("Free Space #1", PgConnectionSettings.Parse(Base + "Application Name='Free Space #1'").ApplicationName);
}

public sealed class PgConnectionSettingsToStringTests
{
    private static readonly PgConnectionSettings Settings = PgConnectionSettings.Parse("Host=h;Port=6543;Database=d;Username=u;Password=hunter2-secret;Ssl Mode=Require");

    [Fact] public void ToString_NeverContainsThePassword() => Assert.False(Settings.ToString().Contains("hunter2", StringComparison.Ordinal));
    [Fact] public void ToString_ShowsTheHost() => Assert.Contains("Host=h", Settings.ToString());
    [Fact] public void ToString_ShowsThePort() => Assert.Contains("Port=6543", Settings.ToString());
    [Fact] public void ToString_ShowsTheDatabaseAndUser() { Assert.Contains("Database=d", Settings.ToString()); Assert.Contains("Username=u", Settings.ToString()); }
    [Fact] public void ToString_MarksTheRedaction() => Assert.Contains("Password=***", Settings.ToString());
    [Fact] public void ToString_ShowsTheSslMode() => Assert.Contains("Require", Settings.ToString());
}

/// <summary>F-06: a database password and every row must not cross a network in plain text just because nobody set Ssl Mode.</summary>
public sealed class PgConnectionSettingsLoopbackDefaultTests
{
    private static string With(string host) => $"Host={host};Database=d;Username=u;Password=p";

    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST")]
    [InlineData("127.0.0.1")]
    [InlineData("127.5.4.3")]
    [InlineData("::1")]
    public void Loopback_HostsWithoutSslMode_StayPlainText(string host) => Assert.Equal(PgSslMode.Disable, PgConnectionSettings.Parse(With(host)).SslMode);

    [Fact] public void Loopback_ExplicitRequire_IsKept() => Assert.Equal(PgSslMode.Require, PgConnectionSettings.Parse(With("127.0.0.1") + ";Ssl Mode=Require").SslMode);

    [Fact]
    public void Loopback_SettingsBuiltInCode_DefaultToPlainText()
        => Assert.Equal(PgSslMode.Disable, new PgConnectionSettings { Host = "localhost", Database = "d", Username = "u", Password = "p" }.SslMode);
}

public sealed class PgConnectionSettingsRemoteDefaultTests
{
    private static string With(string host) => $"Host={host};Database=d;Username=u;Password=p";

    [Theory]
    [InlineData("db.example")]
    [InlineData("10.0.0.5")]
    [InlineData("localhost.evil.example")]
    [InlineData("127.0.0.1.evil.example")]
    [InlineData("0.0.0.0")]
    public void Remote_HostsWithoutSslMode_RequireTls(string host) => Assert.Equal(PgSslMode.Require, PgConnectionSettings.Parse(With(host)).SslMode);

    [Fact] public void Remote_ExplicitDisable_IsAnExplicitChoiceAndIsKept() => Assert.Equal(PgSslMode.Disable, PgConnectionSettings.Parse(With("db.example") + ";Ssl Mode=Disable").SslMode);

    [Fact]
    public void Remote_TrustServerCertificate_DoesNotWeakenTheMode()
        => Assert.Equal(PgSslMode.Require, PgConnectionSettings.Parse(With("db.example") + ";Trust Server Certificate=true").SslMode);

    [Fact]
    public void Remote_SettingsBuiltInCode_AlsoDefaultToRequire()
        => Assert.Equal(PgSslMode.Require, new PgConnectionSettings { Host = "db.example", Database = "d", Username = "u", Password = "p" }.SslMode);

    [Fact]
    public void Remote_ToString_ReportsTheEffectiveMode()
        => Assert.Contains("Ssl Mode=Require", PgConnectionSettings.Parse(With("db.example")).ToString());
}
