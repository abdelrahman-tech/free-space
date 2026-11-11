using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;
using FreeSpace.Web.Tests.Support;

namespace FreeSpace.Web.Tests.Api;

public sealed class UserCreateTests : ServerTestBase
{
    private static CreateUserRequest InstructorRequest(string? username = null, string? password = "Instructor-Pass-1!", string? employeeId = "E-100", InstructorTitle? title = InstructorTitle.Doctor, string? email = "dr.x@college.test", string[]? codes = null)
        => new(UserType.Instructor, username ?? Scenario.Unique("dr."), "Dr. X", email, password, employeeId, title, "Physics", null, codes);

    [Fact]
    public async Task Create_Instructor_Returns201WithLocationAndNeverEchoesSecrets()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/users", InstructorRequest("dr.created"));
        Assert.Equal(201, response.Code);
        UserDto user = response.As<UserDto>();
        Assert.Equal($"/api/users/{user.Id}", response.Header("Location"));
        Assert.Equal(UserType.Instructor, user.UserType);
        Assert.True(user.IsActive);
        Assert.Equal("E-100", user.EmployeeId);
        Assert.False(response.Body.Contains("assword", StringComparison.OrdinalIgnoreCase));   // neither "password" nor "passwordHash" may appear
        Assert.False(response.Body.Contains("PBKDF2", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Create_Instructor_GetsTheDefaultInstructorPermissionsOnly()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = (await admin.PostAsync("/api/users", InstructorRequest())).As<UserDto>();
        Assert.Equal(PermissionCodes.InstructorDefaults.OrderBy(code => code), user.Permissions.OrderBy(code => code));
        Assert.DoesNotContain(PermissionCodes.ManageUsers, user.Permissions);
    }

    [Fact]
    public async Task Create_Admin_GetsEveryPermissionByDefault()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateAdminAsync(admin);
        Assert.Equal(PermissionCodes.All.OrderBy(code => code), user.Permissions.OrderBy(code => code));
        Assert.Equal("Office 1", user.Office);
    }

    [Fact]
    public async Task Create_NewAccount_CanLogInWithTheGivenPassword()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin, password: "Brand-New-Pass-9");
        ApiResponse login = await Anonymous().LoginAsync(user.Username, "Brand-New-Pass-9");
        Assert.Equal(200, login.Code);
        Assert.Equal(user.Id, login.As<SessionDto>().User.Id);
    }

    [Fact]
    public async Task Create_DuplicateUsernameIgnoringCaseAndPadding_Returns409()
    {
        ApiClient admin = await AdminAsync();
        await admin.PostAsync("/api/users", InstructorRequest("Dr.Taken"));
        Assert.Equal(409, (await admin.PostAsync("/api/users", InstructorRequest("dr.taken"))).Code);
        Assert.Equal(409, (await admin.PostAsync("/api/users", InstructorRequest("  Dr.Taken  "))).Code);
    }

    [Fact]
    public async Task Create_PasswordShorterThanEight_Returns400()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.PostAsync("/api/users", InstructorRequest(password: "short7!"));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").EnumerateObject().Any());
        Assert.Equal(400, (await admin.PostAsync("/api/users", InstructorRequest(password: null))).Code);
    }

    [Fact]
    public async Task Create_InstructorWithoutEmployeeIdOrTitle_Returns400()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(400, (await admin.PostAsync("/api/users", InstructorRequest(employeeId: null))).Code);
        ApiResponse noTitle = await admin.PostAsync("/api/users", InstructorRequest(title: null));
        Assert.Equal(400, noTitle.Code);
        Assert.True(noTitle.Json.GetProperty("errors").TryGetProperty("title", out _));
    }

    [Fact]
    public async Task Create_UnknownPermissionCode_Returns400AndCreatesNothing()
    {
        ApiClient admin = await AdminAsync();
        string username = Scenario.Unique("dr.");
        ApiResponse response = await admin.PostAsync("/api/users", InstructorRequest(username, codes: [PermissionCodes.ViewRooms, "FLY_THE_BUILDING"]));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty("permissionCodes", out _));
        Assert.Equal(401, (await Anonymous().LoginAsync(username, "Instructor-Pass-1!")).Code);
    }

    [Fact]
    public async Task Create_InvalidUsernamesAndEmails_Return400()
    {
        ApiClient admin = await AdminAsync();
        foreach (string badName in new[] { "ab", "has space", "semi;colon", new string('a', 65), "" })
            Assert.Equal(400, (await admin.PostAsync("/api/users", InstructorRequest(badName))).Code);
        Assert.Equal(400, (await admin.PostAsync("/api/users", InstructorRequest(email: "not-an-email"))).Code);
    }

    [Fact]
    public async Task Create_UnknownUserTypeOrMissingBody_Returns400()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(400, (await admin.PostRawAsync("/api/users", "{\"userType\":\"Janitor\",\"username\":\"abc\",\"fullName\":\"A\",\"password\":\"Long-Enough-1\"}")).Code);
        Assert.Equal(400, (await admin.PostRawAsync("/api/users", "{\"userType\":2,\"username\":\"abc\",\"fullName\":\"A\",\"password\":\"Long-Enough-1\"}")).Code);
        Assert.Equal(400, (await admin.PostRawAsync("/api/users", "")).Code);
    }
}

public sealed class UserAccessControlTests : ServerTestBase
{
    [Fact]
    public async Task Access_InstructorWithoutManageUsers_IsForbiddenFromEveryUserEndpoint()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto self) = await NewInstructorSessionAsync(admin);
        Guid anyone = self.Id;
        Assert.Equal(403, (await instructor.GetAsync("/api/users")).Code);
        Assert.Equal(403, (await instructor.GetAsync($"/api/users/{anyone}")).Code);
        Assert.Equal(403, (await instructor.PostAsync("/api/users", new CreateUserRequest(UserType.Admin, "sneaky.admin", "S", null, "Long-Enough-1"))).Code);
        Assert.Equal(403, (await instructor.PutAsync($"/api/users/{anyone}", new UpdateUserRequest("New Name", null))).Code);
        Assert.Equal(403, (await instructor.PutAsync($"/api/users/{anyone}/permissions", new SetPermissionsRequest([PermissionCodes.ManageUsers]))).Code);
        Assert.Equal(403, (await instructor.PostAsync($"/api/users/{anyone}/reset-password", new ResetPasswordRequest("Long-Enough-1"))).Code);
        Assert.Equal(403, (await instructor.DeleteAsync($"/api/users/{anyone}")).Code);
    }

    [Fact]
    public async Task Access_Anonymous_Gets401OnEveryUserEndpoint()
    {
        ApiClient anonymous = Anonymous();
        Guid id = Guid.NewGuid();
        Assert.Equal(401, (await anonymous.GetAsync("/api/users")).Code);
        Assert.Equal(401, (await anonymous.GetAsync($"/api/users/{id}")).Code);
        Assert.Equal(401, (await anonymous.PostAsync("/api/users", new object())).Code);
        Assert.Equal(401, (await anonymous.PutAsync($"/api/users/{id}", new object())).Code);
        Assert.Equal(401, (await anonymous.DeleteAsync($"/api/users/{id}")).Code);
    }

    [Fact]
    public async Task Access_InstructorGrantedManageUsers_CanThenManageUsersImmediately()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto self) = await NewInstructorSessionAsync(admin);
        Assert.Equal(403, (await instructor.GetAsync("/api/users")).Code);
        await admin.PutAsync($"/api/users/{self.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms, PermissionCodes.ManageUsers]));
        Assert.Equal(200, (await instructor.GetAsync("/api/users")).Code);                  // no re-login needed
    }

    [Fact]
    public async Task Access_ManageUsersRevoked_TakesEffectOnTheExistingSession()
    {
        ApiClient admin = await AdminAsync();
        UserDto second = await Scenario.CreateAdminAsync(admin);
        ApiClient secondClient = await SignedInAsync(second.Username);
        Assert.Equal(200, (await secondClient.GetAsync("/api/users")).Code);
        await admin.PutAsync($"/api/users/{second.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms]));
        Assert.Equal(403, (await secondClient.GetAsync("/api/users")).Code);
    }

    [Fact]
    public async Task Access_AdminWithoutManageUsers_IsStillForbidden_SoTheRoleAloneGrantsNothing()
    {
        ApiClient admin = await AdminAsync();
        UserDto limited = await Scenario.CreateAdminAsync(admin, permissionCodes: [PermissionCodes.ViewRooms, PermissionCodes.ManageRooms]);
        ApiClient client = await SignedInAsync(limited.Username);
        Assert.Equal(403, (await client.GetAsync("/api/users")).Code);
        Assert.Equal(200, (await client.GetAsync("/api/rooms")).Code);
    }
}

public sealed class UserListAndGetTests : ServerTestBase
{
    [Fact]
    public async Task List_ReturnsEveryoneSortedByUsernameIgnoringCase()
    {
        ApiClient admin = await AdminAsync();
        await Scenario.CreateInstructorAsync(admin, "zed.user");
        await Scenario.CreateInstructorAsync(admin, "Alpha.user");
        await Scenario.CreateInstructorAsync(admin, "mid.user");
        string[] names = (await admin.GetAsync("/api/users")).As<List<UserDto>>().Select(user => user.Username).ToArray();
        Assert.Equal(names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(), names);
        Assert.Contains("Alpha.user", names);
        Assert.Contains(TestServer.AdminUsername, names);
    }

    [Fact]
    public async Task List_FilteredByType_ReturnsOnlyThatType()
    {
        ApiClient admin = await AdminAsync();
        await Scenario.CreateInstructorAsync(admin);
        List<UserDto> instructors = (await admin.GetAsync("/api/users?type=Instructor")).As<List<UserDto>>();
        List<UserDto> admins = (await admin.GetAsync("/api/users?type=Admin")).As<List<UserDto>>();
        Assert.True(instructors.Count >= 1 && instructors.All(user => user.UserType == UserType.Instructor));
        Assert.True(admins.Count >= 1 && admins.All(user => user.UserType == UserType.Admin));
    }

    [Fact]
    public async Task List_UnknownOrNumericType_Returns400()
    {
        ApiClient admin = await AdminAsync();
        Assert.Equal(400, (await admin.GetAsync("/api/users?type=Student")).Code);
        Assert.Equal(400, (await admin.GetAsync("/api/users?type=1")).Code);
    }

    [Fact]
    public async Task List_IncludesDeactivatedAccounts_SoTheyCanBeReactivated()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        await admin.DeleteAsync($"/api/users/{user.Id}");
        UserDto listed = (await admin.GetAsync("/api/users")).As<List<UserDto>>().Single(candidate => candidate.Id == user.Id);
        Assert.False(listed.IsActive);
    }

    [Fact]
    public async Task List_NeverContainsPasswordMaterial()
    {
        ApiClient admin = await AdminAsync();
        await Scenario.CreateInstructorAsync(admin);
        ApiResponse response = await admin.GetAsync("/api/users");
        Assert.False(response.Body.Contains("assword", StringComparison.OrdinalIgnoreCase));
        Assert.False(response.Body.Contains("PBKDF2", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Get_ExistingUser_ReturnsItsProfileAndPermissions()
    {
        ApiClient admin = await AdminAsync();
        UserDto created = await Scenario.CreateInstructorAsync(admin);
        UserDto fetched = (await admin.GetAsync($"/api/users/{created.Id}")).As<UserDto>();
        Assert.Equal(created.Username, fetched.Username);
        Assert.Equal(created.EmployeeId, fetched.EmployeeId);
        Assert.Equal(created.Permissions.Order(), fetched.Permissions.Order());
    }

    [Fact]
    public async Task Get_DeactivatedUser_IsStillReadableSoItCanBeReactivated()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        await admin.DeleteAsync($"/api/users/{user.Id}");
        UserDto fetched = (await admin.GetAsync($"/api/users/{user.Id}")).As<UserDto>();
        Assert.False(fetched.IsActive);
        Assert.Equal(user.Username, fetched.Username);
    }

    [Fact]
    public async Task Get_UnknownId_Returns404() => Assert.Equal(404, (await (await AdminAsync()).GetAsync($"/api/users/{Guid.NewGuid()}")).Code);

    [Fact]
    public async Task Get_NotAGuid_DoesNotReachTheHandlerAndIsAProblemResponse()
    {
        ApiResponse response = await (await AdminAsync()).GetAsync("/api/users/not-a-guid");
        Assert.True(response.Code is 404 or 405);
        Assert.True(response.IsProblem);
    }

    [Fact]
    public async Task Get_EmptyGuid_Returns404() => Assert.Equal(404, (await (await AdminAsync()).GetAsync($"/api/users/{Guid.Empty}")).Code);
}

public sealed class UserUpdateTests : ServerTestBase
{
    [Fact]
    public async Task Update_NameAndEmail_ArePersistedAndOtherFieldsKept()
    {
        ApiClient admin = await AdminAsync();
        UserDto created = await Scenario.CreateInstructorAsync(admin);
        ApiResponse response = await admin.PutAsync($"/api/users/{created.Id}", new UpdateUserRequest("  Prof. New Name  ", "new.mail@college.test"));
        Assert.Equal(200, response.Code);
        UserDto updated = (await admin.GetAsync($"/api/users/{created.Id}")).As<UserDto>();
        Assert.Equal("Prof. New Name", updated.FullName);
        Assert.Equal("new.mail@college.test", updated.Email);
        Assert.Equal(created.Username, updated.Username);
        Assert.Equal(created.EmployeeId, updated.EmployeeId);
        Assert.Equal(created.Permissions.Order(), updated.Permissions.Order());
    }

    [Fact]
    public async Task Update_NullEmail_ClearsIt()
    {
        ApiClient admin = await AdminAsync();
        UserDto created = await Scenario.CreateInstructorAsync(admin);
        await admin.PutAsync($"/api/users/{created.Id}", new UpdateUserRequest("Name", null));
        Assert.Null((await admin.GetAsync($"/api/users/{created.Id}")).As<UserDto>().Email);
    }

    [Fact]
    public async Task Update_BlankOrMissingName_Returns400AndKeepsTheOldName()
    {
        ApiClient admin = await AdminAsync();
        UserDto created = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(400, (await admin.PutAsync($"/api/users/{created.Id}", new UpdateUserRequest("   ", null))).Code);
        Assert.Equal(400, (await admin.PutAsync($"/api/users/{created.Id}", new UpdateUserRequest(null, null))).Code);
        Assert.Equal(created.FullName, (await admin.GetAsync($"/api/users/{created.Id}")).As<UserDto>().FullName);
    }

    [Fact]
    public async Task Update_InvalidEmail_Returns400() 
    {
        ApiClient admin = await AdminAsync();
        UserDto created = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(400, (await admin.PutAsync($"/api/users/{created.Id}", new UpdateUserRequest("Name", "no-at-sign"))).Code);
    }

    [Fact]
    public async Task Update_OverlongName_Returns400()
    {
        ApiClient admin = await AdminAsync();
        UserDto created = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(400, (await admin.PutAsync($"/api/users/{created.Id}", new UpdateUserRequest(new string('n', 201), null))).Code);
    }

    [Fact]
    public async Task Update_UnknownUser_Returns404() => Assert.Equal(404, (await (await AdminAsync()).PutAsync($"/api/users/{Guid.NewGuid()}", new UpdateUserRequest("Name", null))).Code);

    [Fact]
    public async Task Update_ExtraFieldsInTheBody_CannotChangeUsernameTypeOrActivation()
    {
        ApiClient admin = await AdminAsync();
        UserDto created = await Scenario.CreateInstructorAsync(admin);
        await admin.PostRawAsync($"/api/users/{created.Id}", "{}");                    // wrong verb: must not matter
        ApiResponse response = await admin.SendAsync(HttpMethod.Put, $"/api/users/{created.Id}", new { fullName = "Renamed", username = "hijacked.name", userType = "Admin", isActive = false });
        Assert.Equal(200, response.Code);
        UserDto after = (await admin.GetAsync($"/api/users/{created.Id}")).As<UserDto>();
        Assert.Equal(created.Username, after.Username);
        Assert.Equal(UserType.Instructor, after.UserType);
        Assert.True(after.IsActive);
    }
}

public sealed class UserPermissionTests : ServerTestBase
{
    [Fact]
    public async Task SetPermissions_ReplacesTheWholeSet()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        ApiResponse response = await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewReports]));
        Assert.Equal(200, response.Code);
        Assert.Equal([PermissionCodes.ViewReports], response.As<UserDto>().Permissions);
    }

    [Fact]
    public async Task SetPermissions_DuplicatesAndPadding_AreCollapsed()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        UserDto updated = (await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms, $" {PermissionCodes.ViewRooms} "]))).As<UserDto>();
        Assert.Equal([PermissionCodes.ViewRooms], updated.Permissions);
    }

    [Fact]
    public async Task SetPermissions_EmptySet_IsAllowedForAnInstructor()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        Assert.Empty((await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([]))).As<UserDto>().Permissions);
    }

    [Fact]
    public async Task SetPermissions_UnknownCode_Returns400AndChangesNothing()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(400, (await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms, "view_rooms"]))).Code);   // codes are case-sensitive
        Assert.Equal(user.Permissions.Order(), (await admin.GetAsync($"/api/users/{user.Id}")).As<UserDto>().Permissions.Order());
    }

    [Fact]
    public async Task SetPermissions_MissingPermissionCodes_Returns400NamingTheField()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        ApiResponse response = await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest(null));
        Assert.Equal(400, response.Code);
        Assert.True(response.Json.GetProperty("errors").TryGetProperty("permissionCodes", out _));
    }

    [Fact]
    public async Task SetPermissions_StrippingTheLastUserManager_Returns409AndKeepsTheRight()
    {
        ApiClient admin = await AdminAsync();
        UserDto root = (await admin.GetAsync("/api/auth/me")).As<SessionDto>().User;
        ApiResponse response = await admin.PutAsync($"/api/users/{root.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms]));
        Assert.Equal(409, response.Code);
        Assert.Contains(PermissionCodes.ManageUsers, (await admin.GetAsync($"/api/users/{root.Id}")).As<UserDto>().Permissions);
    }

    [Fact]
    public async Task SetPermissions_StrippingAManagerWhileAnotherExists_Succeeds()
    {
        ApiClient admin = await AdminAsync();
        UserDto root = (await admin.GetAsync("/api/auth/me")).As<SessionDto>().User;
        await Scenario.CreateAdminAsync(admin);                                               // a second manager
        Assert.Equal(200, (await admin.PutAsync($"/api/users/{root.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms]))).Code);
    }

    [Fact]
    public async Task SetPermissions_OnlyOtherManagerIsDeactivated_TheLastActiveOneStillCannotBeStripped()
    {
        ApiClient admin = await AdminAsync();
        UserDto root = (await admin.GetAsync("/api/auth/me")).As<SessionDto>().User;
        UserDto second = await Scenario.CreateAdminAsync(admin);
        await admin.DeleteAsync($"/api/users/{second.Id}");                                   // soft-deleted managers do not count
        Assert.Equal(409, (await admin.PutAsync($"/api/users/{root.Id}/permissions", new SetPermissionsRequest([]))).Code);
    }

    [Fact]
    public async Task SetPermissions_UnknownUser_Returns404() => Assert.Equal(404, (await (await AdminAsync()).PutAsync($"/api/users/{Guid.NewGuid()}/permissions", new SetPermissionsRequest([]))).Code);

    [Fact]
    public async Task SetPermissions_RevokingViewRooms_BlocksTheTargetsOpenSessionAtOnce()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto user) = await NewInstructorSessionAsync(admin);
        Assert.Equal(200, (await instructor.GetAsync("/api/rooms")).Code);
        await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([]));
        Assert.Equal(403, (await instructor.GetAsync("/api/rooms")).Code);
    }
}

public sealed class UserDeleteTests : ServerTestBase
{
    [Fact]
    public async Task Delete_Instructor_Returns204AndBlocksLogin()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/users/{user.Id}")).Code);
        Assert.Equal(401, (await Anonymous().LoginAsync(user.Username, TestServer.DefaultPassword)).Code);
        Assert.False((await admin.GetAsync($"/api/users/{user.Id}")).As<UserDto>().IsActive);
    }

    [Fact]
    public async Task Delete_SignsOutTheirExistingSessionsImmediately()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto user) = await NewInstructorSessionAsync(admin);
        Assert.Equal(200, (await instructor.GetAsync("/api/auth/me")).Code);
        await admin.DeleteAsync($"/api/users/{user.Id}");
        Assert.Equal(401, (await instructor.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Delete_InstructorInsideARoom_ChecksThemOutAndFreesTheRoom()
    {
        ApiClient admin = await AdminAsync();
        RoomDto room = await Scenario.CreateRoomAsync(admin);
        TestPhone phone = await ReadyPhoneAsync(admin);
        await phone.CheckInAsync(room.QrCode!.Token);
        Assert.Equal(204, (await admin.DeleteAsync($"/api/users/{phone.Instructor.Id}")).Code);
        Assert.Equal(RoomStatus.Available, (await admin.GetAsync($"/api/rooms/{room.Id}")).As<RoomDto>().Status);
    }

    [Fact]
    public async Task Delete_RevokesEveryDeviceOfTheInstructor()
    {
        ApiClient admin = await AdminAsync();
        TestPhone phone = await ReadyPhoneAsync(admin);
        await admin.DeleteAsync($"/api/users/{phone.Instructor.Id}");
        DeviceDto device = (await admin.GetAsync($"/api/devices?userId={phone.Instructor.Id}")).As<List<DeviceDto>>().Single();
        Assert.Equal(DeviceStatus.Revoked, device.Status);
    }

    [Fact]
    public async Task Delete_OwnAccount_Returns409AndStaysSignedIn()
    {
        ApiClient admin = await AdminAsync();
        UserDto root = (await admin.GetAsync("/api/auth/me")).As<SessionDto>().User;
        Assert.Equal(409, (await admin.DeleteAsync($"/api/users/{root.Id}")).Code);
        Assert.Equal(200, (await admin.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task Delete_AnotherUserManager_Succeeds_BecauseTheActingManagerRemains()
    {
        // "Last manager" cannot be reached through delete: the acting account is itself an active manager, so the
        // guard only fires for stale sessions or races. The reachable contract is that managers can retire each other.
        ApiClient admin = await AdminAsync();
        UserDto second = await Scenario.CreateAdminAsync(admin);
        ApiClient secondClient = await SignedInAsync(second.Username);
        UserDto root = (await admin.GetAsync("/api/auth/me")).As<SessionDto>().User;
        Assert.Equal(204, (await secondClient.DeleteAsync($"/api/users/{root.Id}")).Code);
        Assert.Equal(401, (await admin.GetAsync("/api/auth/me")).Code);
        Assert.Equal(200, (await secondClient.GetAsync("/api/users")).Code);
    }

    [Fact]
    public async Task Delete_ManagerWhoAlreadyLostTheRight_StillCannotDeleteOthers()
    {
        ApiClient admin = await AdminAsync();
        UserDto second = await Scenario.CreateAdminAsync(admin);
        ApiClient secondClient = await SignedInAsync(second.Username);
        UserDto victim = await Scenario.CreateInstructorAsync(admin);
        await admin.PutAsync($"/api/users/{second.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms]));
        Assert.Equal(403, (await secondClient.DeleteAsync($"/api/users/{victim.Id}")).Code);
    }

    [Fact]
    public async Task Delete_UnknownUser_Returns404() => Assert.Equal(404, (await (await AdminAsync()).DeleteAsync($"/api/users/{Guid.NewGuid()}")).Code);

    [Fact]
    public async Task Delete_AlreadyDeletedUser_IsIdempotentAndSucceedsAgain()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        await admin.DeleteAsync($"/api/users/{user.Id}");
        Assert.Equal(204, (await admin.DeleteAsync($"/api/users/{user.Id}")).Code);
    }

    [Fact]
    public async Task Delete_DoesNotAffectOtherUsersSessions()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient bystander, _) = await NewInstructorSessionAsync(admin);
        UserDto victim = await Scenario.CreateInstructorAsync(admin);
        await admin.DeleteAsync($"/api/users/{victim.Id}");
        Assert.Equal(200, (await bystander.GetAsync("/api/auth/me")).Code);
    }
}

public sealed class UserActivateAndResetTests : ServerTestBase
{
    [Fact]
    public async Task Activate_AfterDelete_AllowsLoginAgain()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        await admin.DeleteAsync($"/api/users/{user.Id}");
        ApiResponse response = await admin.PostAsync($"/api/users/{user.Id}/activate");
        Assert.Equal(200, response.Code);
        Assert.True(response.As<UserDto>().IsActive);
        Assert.Equal(200, (await Anonymous().LoginAsync(user.Username, TestServer.DefaultPassword)).Code);
    }

    [Fact]
    public async Task Activate_AfterDelete_RestoresTheSamePermissions()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        await admin.PutAsync($"/api/users/{user.Id}/permissions", new SetPermissionsRequest([PermissionCodes.ViewRooms, PermissionCodes.ViewReports]));
        await admin.DeleteAsync($"/api/users/{user.Id}");
        UserDto restored = (await admin.PostAsync($"/api/users/{user.Id}/activate")).As<UserDto>();
        Assert.Equal(new[] { PermissionCodes.ViewReports, PermissionCodes.ViewRooms }, restored.Permissions.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Activate_AlreadyActiveUser_IsAHarmlessNoOp()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(200, (await admin.PostAsync($"/api/users/{user.Id}/activate")).Code);
    }

    [Fact]
    public async Task Activate_UnknownUser_Returns404() => Assert.Equal(404, (await (await AdminAsync()).PostAsync($"/api/users/{Guid.NewGuid()}/activate")).Code);

    [Fact]
    public async Task Activate_DoesNotRestoreRevokedDevicesOrOldSessions()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto user) = await NewInstructorSessionAsync(admin);
        TestPhone phone = Track(new TestPhone(instructor, user));
        DeviceDto device = await phone.EnrollAsync();
        await admin.PostAsync($"/api/devices/{device.Id}/approve");
        await admin.DeleteAsync($"/api/users/{user.Id}");
        await admin.PostAsync($"/api/users/{user.Id}/activate");
        Assert.Equal(401, (await instructor.GetAsync("/api/auth/me")).Code);                      // the old cookie stays dead
        Assert.Equal(DeviceStatus.Revoked, (await admin.GetAsync($"/api/devices?userId={user.Id}")).As<List<DeviceDto>>().Single().Status);
    }

    [Fact]
    public async Task ResetPassword_OldPasswordStopsWorkingAndNewOneDoes()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(204, (await admin.PostAsync($"/api/users/{user.Id}/reset-password", new ResetPasswordRequest("A-Fresh-Password-7"))).Code);
        Assert.Equal(401, (await Anonymous().LoginAsync(user.Username, TestServer.DefaultPassword)).Code);
        Assert.Equal(200, (await Anonymous().LoginAsync(user.Username, "A-Fresh-Password-7")).Code);
    }

    [Fact]
    public async Task ResetPassword_SignsOutTheUsersExistingSessions()
    {
        ApiClient admin = await AdminAsync();
        (ApiClient instructor, UserDto user) = await NewInstructorSessionAsync(admin);
        await admin.PostAsync($"/api/users/{user.Id}/reset-password", new ResetPasswordRequest("A-Fresh-Password-7"));
        Assert.Equal(401, (await instructor.GetAsync("/api/auth/me")).Code);
    }

    [Fact]
    public async Task ResetPassword_TooShortOrMissing_Returns400AndKeepsTheOldPassword()
    {
        ApiClient admin = await AdminAsync();
        UserDto user = await Scenario.CreateInstructorAsync(admin);
        Assert.Equal(400, (await admin.PostAsync($"/api/users/{user.Id}/reset-password", new ResetPasswordRequest("short"))).Code);
        Assert.Equal(400, (await admin.PostAsync($"/api/users/{user.Id}/reset-password", new ResetPasswordRequest(null))).Code);
        Assert.Equal(200, (await Anonymous().LoginAsync(user.Username, TestServer.DefaultPassword)).Code);
    }

    [Fact]
    public async Task ResetPassword_UnknownUser_Returns404() => Assert.Equal(404, (await (await AdminAsync()).PostAsync($"/api/users/{Guid.NewGuid()}/reset-password", new ResetPasswordRequest("Long-Enough-1"))).Code);

    [Fact]
    public async Task ResetPassword_ForAnAdminsOwnAccount_KeepsTheAdminSignedInOnlyIfTheyLogInAgain()
    {
        ApiClient admin = await AdminAsync();
        UserDto root = (await admin.GetAsync("/api/auth/me")).As<SessionDto>().User;
        Assert.Equal(204, (await admin.PostAsync($"/api/users/{root.Id}/reset-password", new ResetPasswordRequest("Rotated-Root-Pass-2!"))).Code);
        Assert.Equal(401, (await admin.GetAsync("/api/auth/me")).Code);
        Assert.Equal(200, (await Anonymous().LoginAsync(TestServer.AdminUsername, "Rotated-Root-Pass-2!")).Code);
    }
}

public sealed class PermissionCatalogTests : ServerTestBase
{
    [Fact]
    public async Task Catalog_ListsEverySystemPermission()
    {
        ApiClient admin = await AdminAsync();
        ApiResponse response = await admin.GetAsync("/api/permissions");
        Assert.Equal(200, response.Code);
        Assert.Equal(PermissionCodes.All.Order(StringComparer.Ordinal), response.As<List<PermissionDto>>().Select(permission => permission.Code));
    }

    [Fact]
    public async Task Catalog_IsSortedByCode()
    {
        string[] codes = (await (await AdminAsync()).GetAsync("/api/permissions")).As<List<PermissionDto>>().Select(permission => permission.Code).ToArray();
        Assert.Equal(codes.Order(StringComparer.Ordinal).ToArray(), codes);
    }

    [Fact]
    public async Task Catalog_EveryEntryHasADescription()
        => Assert.All((await (await AdminAsync()).GetAsync("/api/permissions")).As<List<PermissionDto>>(), permission => Assert.False(string.IsNullOrWhiteSpace(permission.Description)));

    [Fact]
    public async Task Catalog_InstructorWithoutManageUsers_Returns403()
    {
        (ApiClient instructor, _) = await NewInstructorSessionAsync(await AdminAsync());
        Assert.Equal(403, (await instructor.GetAsync("/api/permissions")).Code);
    }

    [Fact]
    public async Task Catalog_Anonymous_Returns401() => Assert.Equal(401, (await Anonymous().GetAsync("/api/permissions")).Code);
}
