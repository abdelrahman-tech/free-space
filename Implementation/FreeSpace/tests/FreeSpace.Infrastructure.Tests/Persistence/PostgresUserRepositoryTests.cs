using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public sealed class PostgresUserRepositoryAddTests : DatabaseTestBase
{
    [Fact]
    public async Task Add_Instructor_RoundTripsEveryField()
    {
        Instructor original = Samples.Instructor(email: "Dr.Sample@Example.com", title: InstructorTitle.TeachingAssistant, department: "Physics", fullName: "Sara Ahmed");
        await Users.AddAsync(original, None);
        Instructor loaded = (Instructor)(await Users.FindByIdAsync(original.Id, None))!;
        Assert.Equal(original.Username, loaded.Username);
        Assert.Equal("Sara Ahmed", loaded.FullName);
        Assert.Equal(original.Email, loaded.Email);
        Assert.Equal(original.EmployeeId, loaded.EmployeeId);
        Assert.Equal(InstructorTitle.TeachingAssistant, loaded.Title);
        Assert.Equal("Physics", loaded.Department);
        Assert.Equal(original.CreatedAt, loaded.CreatedAt);
        Assert.True(loaded.IsActive);
    }

    [Fact]
    public async Task Add_Admin_RoundTripsOffice()
    {
        Admin original = Samples.Admin(office: "Dean's Office");
        await Users.AddAsync(original, None);
        Admin loaded = (Admin)(await Users.FindByIdAsync(original.Id, None))!;
        Assert.Equal("Dean's Office", loaded.Office);
        Assert.Equal(UserType.Admin, loaded.UserType);
    }

    [Fact]
    public async Task Add_Permissions_ArePersistedExactly()
    {
        Admin admin = Samples.Admin(permissions: [Samples.Permission(PermissionCodes.ManageUsers), Samples.Permission(PermissionCodes.ViewReports)]);
        await Users.AddAsync(admin, None);
        User loaded = (await Users.FindByIdAsync(admin.Id, None))!;
        Assert.Equal(new[] { PermissionCodes.ManageUsers, PermissionCodes.ViewReports }.Order().ToArray(), loaded.Permissions.Select(permission => permission.Code).Order().ToArray());
    }

    [Fact]
    public async Task Add_PasswordHash_StillVerifiesAfterTheRoundTrip()
    {
        Instructor original = Samples.Instructor();
        await Users.AddAsync(original, None);
        User loaded = (await Users.FindByIdAsync(original.Id, None))!;
        Assert.True(loaded.VerifyPassword("correct-horse-battery"));
        Assert.False(loaded.VerifyPassword("wrong-password-123"));
    }

    [Fact]
    public async Task Add_UsernameDifferingOnlyInCase_IsAConflict()
    {
        await Users.AddAsync(Samples.Instructor(username: "Dr.Case"), None);
        ConflictException error = await Assert.ThrowsAsync<ConflictException>(() => Users.AddAsync(Samples.Admin(username: "dr.CASE"), None));
        Assert.Contains("username", error.Message);
    }

    [Fact]
    public async Task Add_EmailDifferingOnlyInCase_IsAConflict()
    {
        await Users.AddAsync(Samples.Instructor(email: "a.b@example.com"), None);
        ConflictException error = await Assert.ThrowsAsync<ConflictException>(() => Users.AddAsync(Samples.Instructor(email: "A.B@EXAMPLE.COM"), None));
        Assert.Contains("email", error.Message);
    }

    [Fact]
    public async Task Add_DuplicateEmployeeId_IsAConflictAndLeavesNoHalfCreatedUser()
    {
        Instructor first = Samples.Instructor(employeeId: "E-100");
        Instructor second = Samples.Instructor(employeeId: "E-100");
        await Users.AddAsync(first, None);
        ConflictException error = await Assert.ThrowsAsync<ConflictException>(() => Users.AddAsync(second, None));
        Assert.Contains("employee", error.Message);
        Assert.Null(await Users.FindByIdAsync(second.Id, None));
    }

    [Fact]
    public async Task Add_UnknownPermissionCode_RollsTheWholeInsertBack()
    {
        Admin admin = Samples.Admin(permissions: [Samples.Permission("NOT_A_REAL_PERMISSION")]);
        await Assert.ThrowsAsync<DomainValidationException>(() => Users.AddAsync(admin, None));
        Assert.Null(await Users.FindByIdAsync(admin.Id, None));
    }

    [Fact]
    public async Task Add_WithoutEmail_StoresNull()
    {
        Admin admin = Samples.Admin(email: null);
        await Users.AddAsync(admin, None);
        Assert.Null((await Users.FindByIdAsync(admin.Id, None))!.Email);
    }

    [Fact]
    public async Task Add_TwoUsersWithoutEmail_DoNotConflict()
    {
        await Users.AddAsync(Samples.Admin(email: null), None);
        await Users.AddAsync(Samples.Admin(email: null), None);
        Assert.Equal(2, (await Users.ListAsync(null, None)).Count);
    }
}

public sealed class PostgresUserRepositoryFindTests : DatabaseTestBase
{
    [Fact]
    public async Task FindById_ExistingUser_IsReturned()
    {
        Admin admin = Samples.Admin();
        await Users.AddAsync(admin, None);
        Assert.Equal(admin.Id, (await Users.FindByIdAsync(admin.Id, None))!.Id);
    }

    [Fact] public async Task FindById_UnknownId_ReturnsNull() => Assert.Null(await Users.FindByIdAsync(Guid.CreateVersion7(), None));
    [Fact] public async Task FindById_EmptyGuid_ReturnsNull() => Assert.Null(await Users.FindByIdAsync(Guid.Empty, None));

    [Fact]
    public async Task FindById_InactiveUser_IsStillReturnedWithItsFlag()
    {
        Instructor instructor = Samples.Instructor(isActive: false);
        await Users.AddAsync(instructor, None);
        Assert.False((await Users.FindByIdAsync(instructor.Id, None))!.IsActive);
    }

    [Fact]
    public async Task FindById_ReturnsTheRightSubtype()
    {
        Instructor instructor = Samples.Instructor();
        Admin admin = Samples.Admin();
        await Users.AddAsync(instructor, None);
        await Users.AddAsync(admin, None);
        Assert.True(await Users.FindByIdAsync(instructor.Id, None) is Instructor);
        Assert.True(await Users.FindByIdAsync(admin.Id, None) is Admin);
    }

    [Fact]
    public async Task FindByUsername_ExactMatch_IsFound()
    {
        Instructor instructor = Samples.Instructor(username: "dr.exact");
        await Users.AddAsync(instructor, None);
        Assert.Equal(instructor.Id, (await Users.FindByUsernameAsync("dr.exact", None))!.Id);
    }

    [Fact]
    public async Task FindByUsername_IsCaseInsensitive()
    {
        Instructor instructor = Samples.Instructor(username: "Dr.MixedCase");
        await Users.AddAsync(instructor, None);
        Assert.Equal(instructor.Id, (await Users.FindByUsernameAsync("dR.mIXEDcASE", None))!.Id);
    }

    [Fact]
    public async Task FindByUsername_SurroundingWhitespace_IsTrimmed()
    {
        Instructor instructor = Samples.Instructor(username: "dr.trim");
        await Users.AddAsync(instructor, None);
        Assert.NotNull(await Users.FindByUsernameAsync("  dr.trim \t", None));
    }

    [Fact] public async Task FindByUsername_Unknown_ReturnsNull() => Assert.Null(await Users.FindByUsernameAsync("nobody", None));
    [Fact] public async Task FindByUsername_EmptyString_ReturnsNull() => Assert.Null(await Users.FindByUsernameAsync(string.Empty, None));

    [Fact]
    public async Task FindByUsername_SqlInjectionAttempt_ReturnsNullAndDamagesNothing()
    {
        Admin admin = Samples.Admin();
        await Users.AddAsync(admin, None);
        Assert.Null(await Users.FindByUsernameAsync("' OR '1'='1", None));
        Assert.Null(await Users.FindByUsernameAsync("x'; DROP TABLE users; --", None));
        Assert.NotNull(await Users.FindByIdAsync(admin.Id, None));
    }

    [Fact] public async Task FindByUsername_Null_ReturnsNull() => Assert.Null(await Users.FindByUsernameAsync(null!, None));
}

public sealed class PostgresUserRepositoryListTests : DatabaseTestBase
{
    [Fact] public async Task List_EmptyDatabase_ReturnsNothing() => Assert.Empty(await Users.ListAsync(null, None));

    [Fact]
    public async Task List_WithoutFilter_ReturnsBothTypes()
    {
        await Users.AddAsync(Samples.Instructor(), None);
        await Users.AddAsync(Samples.Admin(), None);
        IReadOnlyList<User> users = await Users.ListAsync(null, None);
        Assert.Equal(2, users.Count);
    }

    [Fact]
    public async Task List_InstructorFilter_ReturnsOnlyInstructors()
    {
        await Users.AddAsync(Samples.Instructor(), None);
        await Users.AddAsync(Samples.Admin(), None);
        Assert.All(await Users.ListAsync(UserType.Instructor, None), user => Assert.True(user is Instructor));
        Assert.Equal(1, (await Users.ListAsync(UserType.Instructor, None)).Count);
    }

    [Fact]
    public async Task List_AdminFilter_ReturnsOnlyAdmins()
    {
        await Users.AddAsync(Samples.Instructor(), None);
        await Users.AddAsync(Samples.Admin(), None);
        IReadOnlyList<User> admins = await Users.ListAsync(UserType.Admin, None);
        Assert.Equal(1, admins.Count);
        Assert.True(admins[0] is Admin);
    }

    [Fact]
    public async Task List_IsOrderedByFullNameIgnoringCase()
    {
        await Users.AddAsync(Samples.Admin(fullName: "charlie"), None);
        await Users.AddAsync(Samples.Admin(fullName: "Alice"), None);
        await Users.AddAsync(Samples.Admin(fullName: "bob"), None);
        Assert.Equal(new[] { "Alice", "bob", "charlie" }, (await Users.ListAsync(null, None)).Select(user => user.FullName).ToArray());
    }

    [Fact]
    public async Task List_IncludesEachUsersOwnPermissionsOnly()
    {
        Admin withPermissions = Samples.Admin(fullName: "A", permissions: [Samples.Permission(PermissionCodes.ManageRooms)]);
        Admin without = Samples.Admin(fullName: "B");
        await Users.AddAsync(withPermissions, None);
        await Users.AddAsync(without, None);
        IReadOnlyList<User> users = await Users.ListAsync(null, None);
        Assert.Equal(1, users.Single(user => user.Id == withPermissions.Id).Permissions.Count);
        Assert.Equal(0, users.Single(user => user.Id == without.Id).Permissions.Count);
    }

    [Fact]
    public async Task List_IncludesInactiveUsers()
    {
        await Users.AddAsync(Samples.Admin(isActive: false), None);
        Assert.Equal(1, (await Users.ListAsync(null, None)).Count);
    }
}

public sealed class PostgresUserRepositoryUpdateTests : DatabaseTestBase
{
    [Fact]
    public async Task Update_Profile_IsPersisted()
    {
        Instructor instructor = Samples.Instructor(email: "old@example.com");
        await Users.AddAsync(instructor, None);
        instructor.UpdateProfile("New Name", "new@example.com");
        await Users.UpdateAsync(instructor, None);
        User loaded = (await Users.FindByIdAsync(instructor.Id, None))!;
        Assert.Equal("New Name", loaded.FullName);
        Assert.Equal("new@example.com", loaded.Email);
    }

    [Fact]
    public async Task Update_Password_IsPersisted()
    {
        Admin admin = Samples.Admin();
        await Users.AddAsync(admin, None);
        admin.ChangePassword(PasswordHash.Create("brand-new-secret-1", PasswordHash.MinimumIterations));
        await Users.UpdateAsync(admin, None);
        User loaded = (await Users.FindByIdAsync(admin.Id, None))!;
        Assert.True(loaded.VerifyPassword("brand-new-secret-1"));
        Assert.False(loaded.VerifyPassword("correct-horse-battery"));
    }

    [Fact]
    public async Task Update_DeactivateAndReactivate_ArePersisted()
    {
        Admin admin = Samples.Admin();
        await Users.AddAsync(admin, None);
        admin.Deactivate();
        await Users.UpdateAsync(admin, None);
        Assert.False((await Users.FindByIdAsync(admin.Id, None))!.IsActive);
        admin.Activate();
        await Users.UpdateAsync(admin, None);
        Assert.True((await Users.FindByIdAsync(admin.Id, None))!.IsActive);
    }

    [Fact]
    public async Task Update_Permissions_AreReplacedNotMerged()
    {
        Admin admin = Samples.Admin(permissions: [Samples.Permission(PermissionCodes.ManageUsers), Samples.Permission(PermissionCodes.ViewReports)]);
        await Users.AddAsync(admin, None);
        admin.SetPermissions([Samples.Permission(PermissionCodes.ViewReports), Samples.Permission(PermissionCodes.ManageRooms)]);
        await Users.UpdateAsync(admin, None);
        Assert.Equal(new[] { PermissionCodes.ManageRooms, PermissionCodes.ViewReports }, (await Users.FindByIdAsync(admin.Id, None))!.Permissions.Select(permission => permission.Code).Order().ToArray());
    }

    [Fact]
    public async Task Update_ClearingPermissions_RemovesThemAll()
    {
        Admin admin = Samples.Admin(permissions: [Samples.Permission(PermissionCodes.ManageUsers)]);
        await Users.AddAsync(admin, None);
        admin.SetPermissions([]);
        await Users.UpdateAsync(admin, None);
        Assert.Equal(0, (await Users.FindByIdAsync(admin.Id, None))!.Permissions.Count);
    }

    [Fact]
    public async Task Update_EmailOfAnotherUser_IsAConflictAndChangesNothing()
    {
        await Users.AddAsync(Samples.Admin(email: "taken@example.com"), None);
        Admin other = Samples.Admin(email: "free@example.com", fullName: "Original");
        await Users.AddAsync(other, None);
        other.UpdateProfile("Changed", "TAKEN@example.com");
        await Assert.ThrowsAsync<ConflictException>(() => Users.UpdateAsync(other, None));
        User loaded = (await Users.FindByIdAsync(other.Id, None))!;
        Assert.Equal("Original", loaded.FullName);
        Assert.Equal("free@example.com", loaded.Email);
    }

    [Fact] public async Task Update_UserThatWasNeverAdded_ThrowsNotFound() => await Assert.ThrowsAsync<NotFoundException>(() => Users.UpdateAsync(Samples.Admin(), None));

    [Fact]
    public async Task Update_UnknownPermission_RollsBackTheProfileChangeToo()
    {
        Admin admin = Samples.Admin(fullName: "Stable");
        await Users.AddAsync(admin, None);
        admin.UpdateProfile("Unstable", null);
        admin.SetPermissions([Samples.Permission("MADE_UP")]);
        await Assert.ThrowsAsync<DomainValidationException>(() => Users.UpdateAsync(admin, None));
        Assert.Equal("Stable", (await Users.FindByIdAsync(admin.Id, None))!.FullName);
    }

    [Fact]
    public async Task Update_OneUser_DoesNotTouchAnother()
    {
        Admin first = Samples.Admin(fullName: "First");
        Admin second = Samples.Admin(fullName: "Second");
        await Users.AddAsync(first, None);
        await Users.AddAsync(second, None);
        first.UpdateProfile("First Changed", null);
        await Users.UpdateAsync(first, None);
        Assert.Equal("Second", (await Users.FindByIdAsync(second.Id, None))!.FullName);
    }
}

public sealed class PostgresUserRepositoryCountTests : DatabaseTestBase
{
    private static Admin Holder(bool active = true, string code = PermissionCodes.ManageUsers) => Samples.Admin(isActive: active, permissions: [Samples.Permission(code)]);

    [Fact]
    public async Task CountActiveWithPermission_CountsActiveHolders()
    {
        await Users.AddAsync(Holder(), None);
        await Users.AddAsync(Holder(), None);
        Assert.Equal(2, await Users.CountActiveWithPermissionAsync(PermissionCodes.ManageUsers, Guid.Empty, None));
    }

    [Fact]
    public async Task CountActiveWithPermission_IgnoresInactiveHolders()
    {
        await Users.AddAsync(Holder(active: false), None);
        await Users.AddAsync(Holder(), None);
        Assert.Equal(1, await Users.CountActiveWithPermissionAsync(PermissionCodes.ManageUsers, Guid.Empty, None));
    }

    [Fact]
    public async Task CountActiveWithPermission_ExcludesTheGivenUser()
    {
        Admin me = Holder();
        await Users.AddAsync(me, None);
        await Users.AddAsync(Holder(), None);
        Assert.Equal(1, await Users.CountActiveWithPermissionAsync(PermissionCodes.ManageUsers, me.Id, None));
    }

    [Fact]
    public async Task CountActiveWithPermission_OnlyHolderExcluded_ReturnsZero()
    {
        Admin me = Holder();
        await Users.AddAsync(me, None);
        Assert.Equal(0, await Users.CountActiveWithPermissionAsync(PermissionCodes.ManageUsers, me.Id, None));
    }

    [Fact]
    public async Task CountActiveWithPermission_OtherPermissionsAreNotCounted()
    {
        await Users.AddAsync(Holder(code: PermissionCodes.ViewReports), None);
        Assert.Equal(0, await Users.CountActiveWithPermissionAsync(PermissionCodes.ManageUsers, Guid.Empty, None));
    }

    [Fact] public async Task CountActiveWithPermission_UnknownCode_IsZero() => Assert.Equal(0, await Users.CountActiveWithPermissionAsync("NOPE", Guid.Empty, None));

    [Fact]
    public async Task CountActiveWithPermission_CountsInstructorsAndAdminsAlike()
    {
        await Users.AddAsync(Samples.Instructor(permissions: [Samples.Permission(PermissionCodes.CheckIn)]), None);
        await Users.AddAsync(Samples.Admin(permissions: [Samples.Permission(PermissionCodes.CheckIn)]), None);
        Assert.Equal(2, await Users.CountActiveWithPermissionAsync(PermissionCodes.CheckIn, Guid.Empty, None));
    }
}

public sealed class PostgresPermissionRepositoryTests : DatabaseTestBase
{
    [Fact] public async Task List_ReturnsTheSixSeededPermissions() => Assert.Equal(6, (await Permissions.ListAsync(None)).Count);
    [Fact] public async Task List_IsOrderedByCode() { IReadOnlyList<Permission> list = await Permissions.ListAsync(None); Assert.Equal(list.Select(permission => permission.Code).Order(StringComparer.Ordinal).ToArray(), list.Select(permission => permission.Code).ToArray()); }
    [Fact] public async Task List_MatchesTheDomainCodes() => Assert.Equal(PermissionCodes.All.Order(StringComparer.Ordinal).ToArray(), (await Permissions.ListAsync(None)).Select(permission => permission.Code).ToArray());
    [Fact] public async Task List_EveryPermissionHasADescription() => Assert.All(await Permissions.ListAsync(None), permission => Assert.False(string.IsNullOrWhiteSpace(permission.Description)));
    [Fact] public async Task List_IsRepeatable() => Assert.Equal((await Permissions.ListAsync(None)).Select(permission => permission.Code), (await Permissions.ListAsync(None)).Select(permission => permission.Code));
}
