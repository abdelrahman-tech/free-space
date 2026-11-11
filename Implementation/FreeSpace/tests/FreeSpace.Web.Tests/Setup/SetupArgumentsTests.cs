using FreeSpace.Domain.Common;
using FreeSpace.TestKit;
using FreeSpace.Web.Setup;

namespace FreeSpace.Web.Tests.Setup;

/// <summary>The flags of <c>dotnet run ... -- setup</c>. A typo must produce a clear message, never a half-configured machine.</summary>
public sealed class SetupArgumentsTests
{
    [Fact]
    public void Parse_NoFlags_UsesTheLocalPostgreSqlDefaults()
    {
        SetupArguments arguments = SetupArguments.Parse([]);
        Assert.Equal("127.0.0.1", arguments.Host);
        Assert.Equal(5432, arguments.Port);
        Assert.Equal("postgres", arguments.SuperuserName);
        Assert.Equal("freespace", arguments.DatabaseName);
        Assert.Equal("freespace_app", arguments.RoleName);
        Assert.Equal("admin", arguments.AdminUsername);
        Assert.False(arguments.Force);
    }

    [Fact]
    public void Parse_SpaceSeparatedAndEqualsForms_AreBothAccepted()
    {
        SetupArguments arguments = SetupArguments.Parse(["--port", "5433", "--database=fs_demo", "--force"]);
        Assert.Equal(5433, arguments.Port);
        Assert.Equal("fs_demo", arguments.DatabaseName);
        Assert.True(arguments.Force);
    }

    [Fact] public void Parse_SuperuserPasswordFlag_IsRead() => Assert.Equal("s3cret", SetupArguments.Parse(["--superuser-password", "s3cret"]).SuperuserPassword);

    [Fact]
    public void Parse_UnknownFlag_IsRejectedByName()
        => Assert.Contains("--databse", Assert.Throws<DomainValidationException>(() => SetupArguments.Parse(["--databse", "x"])).Message);

    [Theory]
    [InlineData("0")]
    [InlineData("70000")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("65536")]
    public void ParsePort_InvalidPort_IsRejected(string port) => Assert.Throws<DomainValidationException>(() => SetupArguments.Parse(["--port", port]));

    [Theory]
    [InlineData("Free Space")]
    [InlineData("1db")]
    [InlineData("db;drop")]
    [InlineData("x\"y")]
    [InlineData("")]
    public void ParseName_UnsafeDatabaseName_IsRejected(string name) => Assert.Throws<DomainValidationException>(() => SetupArguments.Parse(["--database", name]));

    [Fact] public void ParseName_UnsafeRoleName_IsRejected() => Assert.Throws<DomainValidationException>(() => SetupArguments.Parse(["--role", "Robert'); DROP TABLE users;--"]));

    [Fact] public void Parse_FlagWithoutValue_IsRejected() => Assert.Throws<DomainValidationException>(() => SetupArguments.Parse(["--host"]));

    [Fact] public void ParseName_ShortAdminUsername_IsRejected() => Assert.Throws<DomainValidationException>(() => SetupArguments.Parse(["--admin-username", "a"]));
}
