using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.Application.Users;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Users;

internal static class UserFixtures
{
    public static UserData NewInstructor(string username = "dr.new", string password = "Fresh-Pass-123", IReadOnlyCollection<string>? codes = null)
        => new(UserType.Instructor, username, "Dr New", "new@college.edu", password, "EMP-NEW", InstructorTitle.Doctor, "Physics", PermissionCodes: codes);

    public static UserData NewAdmin(string username = "admin.new", IReadOnlyCollection<string>? codes = null)
        => new(UserType.Admin, username, "Ada New", "admin.new@college.edu", "Fresh-Pass-123", Office: "Room 12", PermissionCodes: codes);
}

public sealed class UserManagementCreateTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task CreateUserAsync_Instructor_IsActiveWithDefaultPermissionsAndAWorkingPassword()
    {
        User created = await _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor(), CancellationToken.None);
        Instructor stored = (Instructor)(await _world.Users.FindByIdAsync(created.Id, CancellationToken.None))!;
        Assert.True(stored.IsActive);
        Assert.Equal("EMP-NEW", stored.EmployeeId);
        Assert.Equal(InstructorTitle.Doctor, stored.Title);
        Assert.Equal([PermissionCodes.CheckIn, PermissionCodes.ViewRooms], stored.Permissions.Select(permission => permission.Code).OrderBy(code => code, StringComparer.Ordinal).ToArray());
        Assert.True(stored.VerifyPassword("Fresh-Pass-123"));
        Assert.Equal(TestWorld.Start, stored.CreatedAt);
    }

    [Fact]
    public async Task CreateUserAsync_Admin_GetsEveryPermissionByDefault()
    {
        User created = await _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewAdmin(), CancellationToken.None);
        Assert.Equal(PermissionCodes.All.Count, created.Permissions.Count);
        Assert.Equal("Room 12", ((Admin)created).Office);
    }

    [Fact]
    public async Task CreateUserAsync_ExplicitPermissionCodes_ReplaceTheDefaults()
    {
        User created = await _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor(codes: [PermissionCodes.ViewRooms]), CancellationToken.None);
        Assert.Equal(PermissionCodes.ViewRooms, Assert.Single(created.Permissions).Code);
    }

    [Fact] public async Task CreateUserAsync_ExplicitEmptyPermissionList_CreatesAnAccountWithNoRights() => Assert.Empty((await _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor(codes: []), CancellationToken.None)).Permissions);
    [Fact] public async Task CreateUserAsync_InstructorCaller_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.CreateUserAsync(TestWorld.ActorFor(_world.AddInstructor()), UserFixtures.NewInstructor(), CancellationToken.None));
    [Fact] public async Task CreateUserAsync_NullData_Throws() => Assert.Equal("data", await TestData.ValidationParameterAsync(() => _world.UserService.CreateUserAsync(_world.AdminActor, null!, CancellationToken.None)));
    [Fact] public async Task CreateUserAsync_UnknownUserType_IsRejected() => Assert.Equal("UserType", await TestData.ValidationParameterAsync(() => _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor() with { UserType = (UserType)99 }, CancellationToken.None)));
    [Fact] public async Task CreateUserAsync_InstructorWithoutATitle_IsRejected() => Assert.Equal("Title", await TestData.ValidationParameterAsync(() => _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor() with { Title = null }, CancellationToken.None)));
    [Fact] public async Task CreateUserAsync_InstructorWithoutAnEmployeeId_IsRejected() => Assert.Equal("employeeId", await TestData.ValidationParameterAsync(() => _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor() with { EmployeeId = null }, CancellationToken.None)));
    [Fact] public async Task CreateUserAsync_UsernameOfExactlySixtyFourCharacters_IsAccepted() => Assert.Equal(64, (await _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor(username: new string('u', 64)), CancellationToken.None)).Username.Length);
}

public sealed class UserManagementCreateRulesTests
{
    private readonly TestWorld _world = new();

    private async Task<int> UserCountAfterRejectedAsync(UserData data, string expectedParameter)
    {
        Assert.Equal(expectedParameter, await TestData.ValidationParameterAsync(() => _world.UserService.CreateUserAsync(_world.AdminActor, data, CancellationToken.None)));
        return (await _world.Users.ListAsync(null, CancellationToken.None)).Count;
    }

    [Theory]
    [InlineData("dr.new")]
    [InlineData("DR.NEW")]
    [InlineData("  dr.new  ")]
    public async Task CreateUserAsync_DuplicateUsernameIgnoringCaseAndPadding_Conflicts(string duplicate)
    {
        await _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor("dr.new"), CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() => _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor(duplicate), CancellationToken.None));
    }

    [Fact] public async Task CreateUserAsync_UnknownPermissionCode_IsRejectedAndNothingIsStored() => Assert.Equal(1, await UserCountAfterRejectedAsync(UserFixtures.NewInstructor(codes: ["FLY_PLANES"]), "permissionCodes"));

    [Fact]
    public async Task CreateUserAsync_DuplicateAndPaddedPermissionCodes_CollapseToOneEach()
    {
        User created = await _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewInstructor(codes: [PermissionCodes.CheckIn, " CHECK_IN ", PermissionCodes.ViewRooms]), CancellationToken.None);
        Assert.Equal(2, created.Permissions.Count);
    }

    [Fact] public async Task CreateUserAsync_LowerCasePermissionCode_IsRejectedBecauseCodesAreCaseSensitive() => Assert.Equal(1, await UserCountAfterRejectedAsync(UserFixtures.NewInstructor(codes: ["check_in"]), "permissionCodes"));
    [Fact] public async Task CreateUserAsync_NullPermissionCodeEntry_IsRejected() => Assert.Equal(1, await UserCountAfterRejectedAsync(UserFixtures.NewInstructor(codes: [null!]), "permissionCodes"));
    [Fact] public async Task CreateUserAsync_PasswordShorterThanEightCharacters_IsRejected() => Assert.Equal(1, await UserCountAfterRejectedAsync(UserFixtures.NewInstructor(password: "short12"), "plainPassword"));
    [Fact] public async Task CreateUserAsync_BlankUsername_IsRejected() => Assert.Equal(1, await UserCountAfterRejectedAsync(UserFixtures.NewInstructor(username: "   "), "username"));
    [Fact] public async Task CreateUserAsync_UsernameOfSixtyFiveCharacters_IsRejected() => Assert.Equal(1, await UserCountAfterRejectedAsync(UserFixtures.NewInstructor(username: new string('u', 65)), "username"));
}

public sealed class UserManagementUpdateTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task UpdateUserAsync_ChangesTheProfileButNotTheCredentialsOrUsername()
    {
        Instructor instructor = _world.AddInstructor("dr.edit");
        await _world.UserService.UpdateUserAsync(_world.AdminActor, instructor.Id, new UserProfileData("Dr Edited", "edited@college.edu"), CancellationToken.None);
        User stored = (await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!;
        Assert.Equal("Dr Edited", stored.FullName);
        Assert.Equal("edited@college.edu", stored.Email);
        Assert.Equal("dr.edit", stored.Username);
        Assert.True(stored.VerifyPassword(TestWorld.InstructorPassword));
    }

    [Fact] public async Task UpdateUserAsync_NullEmail_ClearsIt() { Instructor instructor = _world.AddInstructor(); await _world.UserService.UpdateUserAsync(_world.AdminActor, instructor.Id, new UserProfileData("Dr Edited", null), CancellationToken.None); Assert.Null((await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!.Email); }
    [Fact] public async Task UpdateUserAsync_MalformedEmail_IsRejectedAndTheProfileIsUntouched() { Instructor instructor = _world.AddInstructor(); await Assert.ThrowsAsync<DomainValidationException>(() => _world.UserService.UpdateUserAsync(_world.AdminActor, instructor.Id, new UserProfileData("Dr Edited", "not-an-email"), CancellationToken.None)); Assert.Equal(instructor.FullName, (await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!.FullName); }
    [Fact] public async Task UpdateUserAsync_BlankFullName_IsRejected() { Instructor instructor = _world.AddInstructor(); Assert.Equal("fullName", await TestData.ValidationParameterAsync(() => _world.UserService.UpdateUserAsync(_world.AdminActor, instructor.Id, new UserProfileData("  ", null), CancellationToken.None))); }
    [Fact] public async Task UpdateUserAsync_UnknownUser_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.UserService.UpdateUserAsync(_world.AdminActor, Guid.CreateVersion7(), new UserProfileData("x y", null), CancellationToken.None));
    [Fact] public async Task UpdateUserAsync_WithoutManageUsers_IsForbidden() { Instructor instructor = _world.AddInstructor(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.UpdateUserAsync(TestWorld.ActorFor(instructor), instructor.Id, new UserProfileData("Self Edit", null), CancellationToken.None)); }
    [Fact] public async Task UpdateUserAsync_NullData_Throws() { Instructor instructor = _world.AddInstructor(); Assert.Equal("data", await TestData.ValidationParameterAsync(() => _world.UserService.UpdateUserAsync(_world.AdminActor, instructor.Id, null!, CancellationToken.None))); }
}

public sealed class UserManagementQueryTests
{
    private readonly TestWorld _world = new();

    [Fact] public async Task GetUserAsync_ReturnsTheRequestedAccount() { Instructor instructor = _world.AddInstructor(); Assert.Equal(instructor.Id, (await _world.UserService.GetUserAsync(_world.AdminActor, instructor.Id, CancellationToken.None)).Id); }
    [Fact] public async Task GetUserAsync_UnknownId_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.UserService.GetUserAsync(_world.AdminActor, Guid.CreateVersion7(), CancellationToken.None));
    [Fact] public async Task GetUserAsync_WithoutManageUsers_IsForbidden() { Instructor instructor = _world.AddInstructor(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.GetUserAsync(TestWorld.ActorFor(instructor), instructor.Id, CancellationToken.None)); }
    [Fact] public async Task GetUserAsync_InactiveAccount_IsStillReturned() { Instructor instructor = _world.AddInstructor("dr.gone", isActive: false); Assert.False((await _world.UserService.GetUserAsync(_world.AdminActor, instructor.Id, CancellationToken.None)).IsActive); }
    [Fact] public async Task GetUserAsync_EmptyGuid_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.UserService.GetUserAsync(_world.AdminActor, Guid.Empty, CancellationToken.None));

    [Fact]
    public async Task ListUsersAsync_IsSortedByUsernameIgnoringCase()
    {
        _world.AddInstructor("zed"); _world.AddInstructor("Alice"); _world.AddInstructor("bob");
        Assert.Equal(["admin.root", "Alice", "bob", "zed"], (await _world.UserService.ListUsersAsync(_world.AdminActor, null, CancellationToken.None)).Select(user => user.Username).ToArray());
    }

    [Fact]
    public async Task ListUsersAsync_FilteredByType_ReturnsOnlyThatType()
    {
        _world.AddInstructor("dr.a"); _world.AddInstructor("dr.b");
        Assert.Equal(2, (await _world.UserService.ListUsersAsync(_world.AdminActor, UserType.Instructor, CancellationToken.None)).Count);
        Assert.Equal("admin.root", Assert.Single(await _world.UserService.ListUsersAsync(_world.AdminActor, UserType.Admin, CancellationToken.None)).Username);
    }

    [Fact] public async Task ListUsersAsync_IncludesDeactivatedAccounts() { _world.AddInstructor("dr.gone", isActive: false); Assert.Equal(2, (await _world.UserService.ListUsersAsync(_world.AdminActor, null, CancellationToken.None)).Count); }
    [Fact] public async Task ListUsersAsync_WithoutManageUsers_IsForbidden() => await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.ListUsersAsync(TestWorld.ActorFor(_world.AddInstructor()), null, CancellationToken.None));
    [Fact] public async Task ListUsersAsync_FilterMatchingNobody_ReturnsAnEmptyList() => Assert.Empty(await _world.UserService.ListUsersAsync(_world.AdminActor, UserType.Instructor, CancellationToken.None));
}

public sealed class UserManagementPermissionsTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task SetPermissionsAsync_ReplacesTheWholeSet()
    {
        Instructor instructor = _world.AddInstructor();
        await _world.UserService.SetPermissionsAsync(_world.AdminActor, instructor.Id, [PermissionCodes.ViewReports], CancellationToken.None);
        Assert.Equal(PermissionCodes.ViewReports, Assert.Single((await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!.Permissions).Code);
    }

    [Fact] public async Task SetPermissionsAsync_EmptySet_RemovesEveryRight() { Instructor instructor = _world.AddInstructor(); await _world.UserService.SetPermissionsAsync(_world.AdminActor, instructor.Id, [], CancellationToken.None); Assert.Empty((await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!.Permissions); }

    [Fact]
    public async Task SetPermissionsAsync_UnknownCode_IsRejectedAndTheOldSetSurvives()
    {
        Instructor instructor = _world.AddInstructor();
        Assert.Equal("permissionCodes", await TestData.ValidationParameterAsync(() => _world.UserService.SetPermissionsAsync(_world.AdminActor, instructor.Id, [PermissionCodes.CheckIn, "NOPE"], CancellationToken.None)));
        Assert.Equal(2, (await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!.Permissions.Count);
    }

    [Fact]
    public async Task SetPermissionsAsync_LastUserManagerStrippingTheirOwnRight_Conflicts()
    {
        await Assert.ThrowsAsync<ConflictException>(() => _world.UserService.SetPermissionsAsync(_world.AdminActor, _world.Admin.Id, [PermissionCodes.ViewRooms], CancellationToken.None));
        Assert.True((await _world.Users.FindByIdAsync(_world.Admin.Id, CancellationToken.None))!.HasPermission(PermissionCodes.ManageUsers));
    }

    [Fact]
    public async Task SetPermissionsAsync_ManagerStrippingTheirOwnRight_IsAllowedWhenAnotherActiveManagerExists()
    {
        _world.AddAdmin("admin.second");
        await _world.UserService.SetPermissionsAsync(_world.AdminActor, _world.Admin.Id, [PermissionCodes.ViewRooms], CancellationToken.None);
        Assert.False((await _world.Users.FindByIdAsync(_world.Admin.Id, CancellationToken.None))!.HasPermission(PermissionCodes.ManageUsers));
    }

    [Fact]
    public async Task SetPermissionsAsync_AnotherManagerThatIsInactive_DoesNotCountAsAReplacement()
    {
        _world.AddAdmin("admin.second");
        User dormant = (await _world.Users.FindByUsernameAsync("admin.second", CancellationToken.None))!;
        dormant.Deactivate();
        await _world.Users.UpdateAsync(dormant, CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() => _world.UserService.SetPermissionsAsync(_world.AdminActor, _world.Admin.Id, [], CancellationToken.None));
    }

    [Fact]
    public async Task SetPermissionsAsync_GrantingManageUsersToAnotherAccount_IsAllowed()
    {
        Instructor instructor = _world.AddInstructor();
        await _world.UserService.SetPermissionsAsync(_world.AdminActor, instructor.Id, [PermissionCodes.ManageUsers], CancellationToken.None);
        Assert.True((await _world.Users.FindByIdAsync(instructor.Id, CancellationToken.None))!.HasPermission(PermissionCodes.ManageUsers));
    }

    [Fact] public async Task SetPermissionsAsync_UnknownUser_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => _world.UserService.SetPermissionsAsync(_world.AdminActor, Guid.CreateVersion7(), [], CancellationToken.None));
    [Fact] public async Task SetPermissionsAsync_WithoutManageUsers_IsForbidden() { Instructor instructor = _world.AddInstructor(); await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.SetPermissionsAsync(TestWorld.ActorFor(instructor), instructor.Id, PermissionCodes.All, CancellationToken.None)); }
    [Fact] public async Task SetPermissionsAsync_NullCollection_Throws() { Instructor instructor = _world.AddInstructor(); Assert.Equal("permissionCodes", await TestData.ValidationParameterAsync(() => _world.UserService.SetPermissionsAsync(_world.AdminActor, instructor.Id, null!, CancellationToken.None))); }
}

public sealed class UserManagementPermissionCatalogTests
{
    private readonly TestWorld _world = new();

    [Fact]
    public async Task ListPermissionsAsync_ReturnsEveryWellKnownPermissionSortedByCode()
    {
        IReadOnlyList<Permission> catalogue = await _world.UserService.ListPermissionsAsync(_world.AdminActor, CancellationToken.None);
        Assert.Equal(PermissionCodes.All.Order(StringComparer.Ordinal).ToArray(), catalogue.Select(permission => permission.Code).ToArray());
    }

    [Fact]
    public async Task ListPermissionsAsync_InstructorCaller_IsForbidden()
        => await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.ListPermissionsAsync(TestWorld.ActorFor(_world.AddInstructor()), CancellationToken.None));

    [Fact]
    public async Task ListPermissionsAsync_AdminWithoutManageUsers_IsForbidden()
    {
        Admin limited = _world.AddAdmin("admin.limited", [PermissionCodes.ViewReports]);
        await Assert.ThrowsAsync<ForbiddenException>(() => _world.UserService.ListPermissionsAsync(TestWorld.ActorFor(limited), CancellationToken.None));
    }

    [Fact]
    public async Task ListPermissionsAsync_CataloguePermissionsCarryADescription()
        => Assert.All(await _world.UserService.ListPermissionsAsync(_world.AdminActor, CancellationToken.None), permission => Assert.False(string.IsNullOrWhiteSpace(permission.Description)));

    [Fact]
    public async Task ListPermissionsAsync_EveryListedCodeCanBeGrantedToANewUser()
    {
        IReadOnlyList<Permission> catalogue = await _world.UserService.ListPermissionsAsync(_world.AdminActor, CancellationToken.None);
        User created = await _world.UserService.CreateUserAsync(_world.AdminActor, UserFixtures.NewAdmin(codes: catalogue.Select(permission => permission.Code).ToArray()), CancellationToken.None);
        Assert.Equal(catalogue.Count, created.Permissions.Count);
    }
}
