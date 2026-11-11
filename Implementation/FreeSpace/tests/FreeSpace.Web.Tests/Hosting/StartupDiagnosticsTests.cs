using System.Net.Sockets;
using FreeSpace.Domain.Common;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;
using FreeSpace.Web.Hosting;

namespace FreeSpace.Web.Tests.Hosting;

/// <summary>A first run must end in a sentence a person can act on, never in a raw stack trace.</summary>
public sealed class StartupDiagnosticsTests
{
    private const string LocalConnection = "Host=127.0.0.1;Port=5432;Database=freespace;Username=freespace;Password=Sup3r-Secret-Pw";

    private static SocketException Refused() => new((int)SocketError.ConnectionRefused);

    [Fact]
    public void Describe_ConnectionRefused_NamesTheAddressAndSuggestsStartingPostgresOrSetup()
    {
        string message = StartupDiagnostics.Describe(new AggregateException(Refused()), LocalConnection)!;
        Assert.Contains("127.0.0.1:5432", message);
        Assert.Contains("PostgreSQL", message);
        Assert.Contains("setup", message);
    }

    [Fact]
    public void Describe_ConnectionRefusedDeepInsideInnerExceptions_IsStillRecognised()
        => Assert.NotNull(StartupDiagnostics.Describe(new InvalidOperationException("outer", new IOException("middle", Refused())), LocalConnection));

    [Fact]
    public void Describe_UnknownHost_NamesTheHost()
    {
        string message = StartupDiagnostics.Describe(new SocketException((int)SocketError.HostNotFound), "Host=db.nowhere.example;Database=d;Username=u;Password=p")!;
        Assert.Contains("db.nowhere.example", message);
    }

    [Fact]
    public void Describe_WrongPassword_SaysSoWithoutRevealingIt()
    {
        string message = StartupDiagnostics.Describe(new PgException("FATAL", "28P01", "password authentication failed", null, null, null), LocalConnection)!;
        Assert.Contains("freespace", message);
        Assert.Contains("password", message.ToLowerInvariant());
        Assert.DoesNotContain("Sup3r-Secret-Pw", message);
    }

    [Fact]
    public void Describe_MissingDatabase_NamesItAndSuggestsSetup()
    {
        string message = StartupDiagnostics.Describe(new PgException("FATAL", "3D000", "database \"freespace\" does not exist", null, null, null), LocalConnection)!;
        Assert.Contains("freespace", message);
        Assert.Contains("setup", message);
    }

    [Fact]
    public void Describe_BadConfiguration_IsLabelledAsAConfigurationProblem()
    {
        string message = StartupDiagnostics.Describe(new DomainValidationException("PublicBaseUrl", "FreeSpace:PublicBaseUrl is required."), null)!;
        Assert.True(message.StartsWith("Configuration problem", StringComparison.Ordinal));
        Assert.Contains("PublicBaseUrl is required", message);
    }

    [Fact]
    public void Describe_TlsNotOffered_PointsAtSslMode()
        => Assert.Contains("Ssl Mode", StartupDiagnostics.Describe(new PgProtocolException("TLS is required but the server does not support it."), "Host=db.example;Database=d;Username=u;Password=p")!);

    [Fact] public void Describe_AnythingElse_IsNotHandled() => Assert.Null(StartupDiagnostics.Describe(new InvalidOperationException("bug"), LocalConnection));

    [Fact]
    public void Describe_UnparseableConnectionString_StillExplainsARefusedConnection()
    {
        string message = StartupDiagnostics.Describe(Refused(), "this is not a connection string")!;
        Assert.Contains("PostgreSQL", message);
    }

    [Fact]
    public void Describe_NeverContainsTheDatabasePassword()
    {
        Exception[] errors = [Refused(), new PgException("FATAL", "28P01", "x", null, null, null), new PgException("FATAL", "3D000", "x", null, null, null), new PgProtocolException("TLS is required")];
        foreach (Exception error in errors) Assert.DoesNotContain("Sup3r-Secret-Pw", StartupDiagnostics.Describe(error, LocalConnection) ?? string.Empty);
    }
}
