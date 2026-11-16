using FreeSpace.Domain.Common;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Setup;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Setup;

/// <summary>The <c>reset-admin</c> command: the way back in when the administrator password is lost or was never the one in the saved file.</summary>
public sealed class AccountRecoveryTests : ServerTestBase
{
    [Fact]
    public async Task Reset_NewPassword_SignsInAndTheOldOneNoLonger()
    {
        string password = await AccountRecovery.ResetAsync(Server.App.Services, TestServer.AdminUsername, CancellationToken.None);
        Assert.Equal(200, (await Anonymous().LoginAsync(TestServer.AdminUsername, password)).Code);
        Assert.Equal(401, (await Anonymous().LoginAsync(TestServer.AdminUsername, TestServer.AdminPassword)).Code);
    }

    [Fact]
    public async Task Reset_UsernameCase_IsIgnored()
    {
        string password = await AccountRecovery.ResetAsync(Server.App.Services, TestServer.AdminUsername.ToUpperInvariant(), CancellationToken.None);
        Assert.Equal(200, (await Anonymous().LoginAsync(TestServer.AdminUsername, password)).Code);
    }

    [Fact]
    public async Task Reset_UnknownUser_NamesTheUserInTheError()
    {
        SetupException error = await Assert.ThrowsAsync<SetupException>(() => AccountRecovery.ResetAsync(Server.App.Services, "nobody.here", CancellationToken.None));
        Assert.Contains("nobody.here", error.Message);
    }

    [Fact]
    public async Task Reset_SessionsOfThatAccount_AreSignedOut()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(200, (await admin.GetAsync("/api/auth/me")).Code);
        await AccountRecovery.ResetAsync(Server.App.Services, TestServer.AdminUsername, CancellationToken.None);
        Assert.Equal(401, (await admin.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Reset_DeactivatedAccount_IsReactivated()
    {
        ApiClient admin = await AdminAsync();
        UserDto instructor = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/users/{instructor.Id}")).Code);
        string password = await AccountRecovery.ResetAsync(Server.App.Services, instructor.Username, CancellationToken.None);
        Assert.Equal(200, (await Anonymous().LoginAsync(instructor.Username, password)).Code);
    }

    [Fact]
    public async Task Reset_InstructorAccounts_CanBeResetToo()
    {
        ApiClient admin = await AdminAsync();
        UserDto instructor = await Scenario.CreateInstructorAsync(admin);
        string password = await AccountRecovery.ResetAsync(Server.App.Services, instructor.Username, CancellationToken.None);
        Assert.Equal(200, (await Anonymous().LoginAsync(instructor.Username, password)).Code);
    }

    [Fact]
    public async Task Reset_EachCall_ReturnsADifferentPassword()
        => Assert.True(await AccountRecovery.ResetAsync(Server.App.Services, TestServer.AdminUsername, CancellationToken.None)
                       != await AccountRecovery.ResetAsync(Server.App.Services, TestServer.AdminUsername, CancellationToken.None));

    [Fact]
    public async Task Reset_AfterManyFailedSignIns_TheNewPasswordStillWorksFromTheSameAddress()
    {
        ApiClient attacker = Anonymous();
        for (int attempt = 0; attempt < 3; attempt++) await attacker.LoginAsync(TestServer.AdminUsername, "wrong-password-" + attempt);
        string password = await AccountRecovery.ResetAsync(Server.App.Services, TestServer.AdminUsername, CancellationToken.None);
        Assert.Equal(200, (await attacker.LoginAsync(TestServer.AdminUsername, password)).Code);
    }
}

public sealed class AccountRecoveryArgumentsTests
{
    [Fact] public void Parse_NoFlags_TargetsTheAccountNamedAdmin() => Assert.Equal("admin", AccountRecoveryArguments.Parse([]).Username);

    [Fact] public void Parse_UsernameFlag_IsRead() => Assert.Equal("dr.hany", AccountRecoveryArguments.Parse(["--username", "dr.hany"]).Username);

    [Fact] public void Parse_EqualsForm_IsAccepted() => Assert.Equal("dr.hany", AccountRecoveryArguments.Parse(["--username=dr.hany"]).Username);

    [Fact] public void Parse_UnknownFlag_IsRejectedByName() => Assert.Contains("--user", Assert.Throws<DomainValidationException>(() => AccountRecoveryArguments.Parse(["--user", "x"])).Message);

    [Fact] public void Parse_MissingValue_IsRejected() => Assert.Throws<DomainValidationException>(() => AccountRecoveryArguments.Parse(["--username"]));

    [Fact] public void Parse_BlankUsername_IsRejected() => Assert.Throws<DomainValidationException>(() => AccountRecoveryArguments.Parse(["--username", "  "]));
}
