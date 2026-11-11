using FreeSpace.Domain.Common;
using FreeSpace.TestKit;
using FreeSpace.Web.Hosting;

namespace FreeSpace.Web.Tests.Hosting;

/// <summary>A machine that has never been set up fails on a missing setting; the message must point at the one command that fixes all of them.</summary>
public sealed class StartupSetupHintTests
{
    private static string Explain(string parameter) => StartupDiagnostics.Describe(new DomainValidationException(parameter, $"FreeSpace:{parameter} is required."), null)!;

    [Fact] public void DescribeMissing_ConnectionString_PointsAtSetup() => Assert.Contains("-- setup", Explain("ConnectionString"));

    [Fact] public void DescribeMissing_SigningKey_PointsAtSetup() => Assert.Contains("-- setup", Explain("SessionSigningKey"));

    [Fact] public void DescribeMissing_PublicBaseUrl_PointsAtSetup() => Assert.Contains("-- setup", Explain("PublicBaseUrl"));

    [Fact] public void DescribeMissing_ConnectionString_KeepsTheOriginalSentence() => Assert.Contains("FreeSpace:ConnectionString is required.", Explain("ConnectionString"));

    [Fact] public void DescribeMissing_UnrelatedSetting_DoesNotMentionSetup() => Assert.DoesNotContain("-- setup", Explain("AllowedHosts"));

    [Fact] public void DescribeMissing_EmptyParameterName_DoesNotMentionSetup() => Assert.DoesNotContain("-- setup", Explain(""));
}
