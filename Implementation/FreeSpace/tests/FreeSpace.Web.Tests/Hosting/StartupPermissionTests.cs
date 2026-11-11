using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;
using FreeSpace.Web.Hosting;

namespace FreeSpace.Web.Tests.Hosting;

/// <summary>"permission denied for schema public": the database exists but the application's user may not create tables in it.</summary>
public sealed class StartupPermissionTests
{
    private const string Connection = "Host=127.0.0.1;Port=5432;Database=freespace;Username=freespace_app;Password=Sup3rS3cretPw";

    private static PgException Pg(string sqlState) => new("ERROR", sqlState, "permission denied for schema public", null, null, null);

    private static string Explain(string sqlState = "42501") => StartupDiagnostics.Describe(Pg(sqlState), Connection)!;

    [Fact] public void DescribePermission_NamesTheUserAndTheDatabase() => Assert.True(Explain().Contains("freespace_app") && Explain().Contains("'freespace'"));

    [Fact] public void DescribePermission_PointsAtSetupWithForce() => Assert.Contains("-- setup --force", Explain());

    [Fact] public void DescribePermission_GivesTheManualGrantForAnAdministrator() => Assert.Contains("GRANT ALL ON SCHEMA public TO freespace_app", Explain());

    [Fact] public void DescribePermission_NeverRevealsThePassword() => Assert.DoesNotContain("Sup3rS3cretPw", Explain());

    [Fact] public void DescribePermission_OtherErrorCodes_AreNotExplainedAsPermissionProblems() => Assert.Null(Explain("42P01"));

    [Fact]
    public void DescribePermission_FoundInsideAWrappingException_IsStillExplained()
        => Assert.Contains("freespace_app", StartupDiagnostics.Describe(new InvalidOperationException("outer", Pg("42501")), Connection)!);
}
