using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

/// <summary>Exercises the abstract <see cref="User"/> through its simplest concrete subclass, <see cref="Admin"/>.</summary>
public sealed class UserTests
{
    // ---- Username --------------------------------------------------------------------------------------------------
    [Fact] public void Username_AcceptsMinimumLengthOfThree() => Assert.Equal("abc", TestData.NewAdmin(username: "abc").Username);
    [Fact] public void Username_RejectsTwoCharacters() => Assert.Equal("username", TestData.ValidationParameter(() => TestData.NewAdmin(username: "ab")));
    [Fact] public void Username_AcceptsSixtyFourCharacters() => Assert.Equal(64, TestData.NewAdmin(username: TestData.Repeat('u', 64)).Username.Length);
    [Fact] public void Username_RejectsSixtyFiveCharacters() => Assert.Equal("username", TestData.ValidationParameter(() => TestData.NewAdmin(username: TestData.Repeat('u', 65))));
    [Fact] public void Username_AcceptsDotUnderscoreAndHyphen() => Assert.Equal("a.b_c-d", TestData.NewAdmin(username: "a.b_c-d").Username);
    [Fact] public void Username_RejectsInnerSpaces() => Assert.Equal("username", TestData.ValidationParameter(() => TestData.NewAdmin(username: "a b c")));
    [Fact] public void Username_RejectsAtSign() => Assert.Equal("username", TestData.ValidationParameter(() => TestData.NewAdmin(username: "bob@college")));
    [Fact] public void Username_RejectsNonAsciiLetters() => Assert.Equal("username", TestData.ValidationParameter(() => TestData.NewAdmin(username: "müller")));
    [Fact] public void Username_TrimsSurroundingWhitespace() => Assert.Equal("alice", TestData.NewAdmin(username: "  alice  ").Username);
    [Fact] public void Username_PreservesCaseForDisplay() => Assert.Equal("AliceB", TestData.NewAdmin(username: "AliceB").Username);

    // ---- FullName --------------------------------------------------------------------------------------------------
    [Fact] public void FullName_IsTrimmed() => Assert.Equal("Sara", TestData.NewAdmin(fullName: "  Sara  ").FullName);
    [Fact] public void FullName_RejectsEmpty() => Assert.Equal("fullName", TestData.ValidationParameter(() => TestData.NewAdmin(fullName: "")));
    [Fact] public void FullName_AcceptsExactly150Characters() => Assert.Equal(150, TestData.NewAdmin(fullName: TestData.Repeat('n', 150)).FullName.Length);
    [Fact] public void FullName_Rejects151Characters() => Assert.Equal("fullName", TestData.ValidationParameter(() => TestData.NewAdmin(fullName: TestData.Repeat('n', 151))));
    [Fact] public void FullName_AcceptsArabicNames() => Assert.Equal("عبدالرحمن عبده شاهين", TestData.NewAdmin(fullName: "عبدالرحمن عبده شاهين").FullName);
    [Fact] public void FullName_RejectsEmbeddedLineBreaks() => Assert.Equal("fullName", TestData.ValidationParameter(() => TestData.NewAdmin(fullName: "Sara\r\nAdmin")));

    // ---- Email -----------------------------------------------------------------------------------------------------
    [Fact] public void Email_NullIsAllowed() => Assert.Null(TestData.NewAdmin(email: null).Email);
    [Fact] public void Email_BlankBecomesNull() => Assert.Null(TestData.NewAdmin(email: "   ").Email);
    [Fact] public void Email_AcceptsASimpleAddress() => Assert.Equal("a@b.co", TestData.NewAdmin(email: "a@b.co").Email);
    [Fact] public void Email_RejectsMissingAtSign() => Assert.Equal("email", TestData.ValidationParameter(() => TestData.NewAdmin(email: "no-at.example.com")));
    [Fact] public void Email_RejectsTwoAtSigns() => Assert.Equal("email", TestData.ValidationParameter(() => TestData.NewAdmin(email: "a@@b.com")));
    [Fact] public void Email_RejectsMissingDomainDot() => Assert.Equal("email", TestData.ValidationParameter(() => TestData.NewAdmin(email: "a@localhost")));
    [Fact] public void Email_RejectsInnerWhitespace() => Assert.Equal("email", TestData.ValidationParameter(() => TestData.NewAdmin(email: "a b@c.com")));
    [Fact] public void Email_AcceptsExactly254Characters() => Assert.Equal(254, TestData.NewAdmin(email: TestData.Repeat('a', 248) + "@b.com").Email!.Length);
    [Fact] public void Email_Rejects255Characters() => Assert.Equal("email", TestData.ValidationParameter(() => TestData.NewAdmin(email: TestData.Repeat('a', 249) + "@b.com")));
    [Fact] public void Email_IsTrimmed() => Assert.Equal("a@b.co", TestData.NewAdmin(email: "  a@b.co ").Email);

    // ---- Constructor -----------------------------------------------------------------------------------------------
    [Fact] public void Constructor_RejectsEmptyId() => Assert.Equal("id", TestData.ValidationParameter(() => TestData.NewAdmin(id: Guid.Empty)));
    [Fact]
    public void Constructor_RejectsMissingPasswordHash()
        => Assert.Equal("passwordHash", TestData.ValidationParameter(() => new Admin(Guid.NewGuid(), "admin.x", "X", null, null!, true, TestData.Now, null)));
    [Fact] public void Constructor_PreservesInactiveFlag() => Assert.False(TestData.NewAdmin(isActive: false).IsActive);
    [Fact] public void Constructor_PreservesCreationTime() => Assert.Equal(TestData.Now, TestData.NewAdmin().CreatedAt);
    [Fact] public void Constructor_NullPermissionsBecomeEmpty() => Assert.Empty(TestData.NewAdmin(permissions: null).Permissions);
    [Fact]
    public void Constructor_CopiesThePermissionSequence()
    {
        List<Permission> source = [new("A_ONE")];
        Admin admin = TestData.NewAdmin(permissions: source);
        source.Add(new Permission("B_TWO"));
        Assert.Equal(1, admin.Permissions.Count);
    }

    // ---- VerifyPassword --------------------------------------------------------------------------------------------
    [Fact] public void VerifyPassword_AcceptsTheRightPassword() => Assert.True(TestData.NewAdmin().VerifyPassword(TestData.ValidPassword));
    [Fact] public void VerifyPassword_RejectsTheWrongPassword() => Assert.False(TestData.NewAdmin().VerifyPassword("nope-nope-nope"));
    [Fact] public void VerifyPassword_RejectsNull() => Assert.False(TestData.NewAdmin().VerifyPassword(null));
    [Fact] public void VerifyPassword_StillVerifiesForInactiveAccounts() => Assert.True(TestData.NewAdmin(isActive: false).VerifyPassword(TestData.ValidPassword));
    [Fact]
    public void VerifyPassword_UsesTheNewPasswordAfterAChange()
    {
        Admin admin = TestData.NewAdmin();
        admin.ChangePassword(TestData.FastPasswordHash("Brand-New-Pass-1"));
        Assert.False(admin.VerifyPassword(TestData.ValidPassword));
        Assert.True(admin.VerifyPassword("Brand-New-Pass-1"));
    }

    // ---- HasPermission ---------------------------------------------------------------------------------------------
    [Fact] public void HasPermission_IsTrueForGrantedCode() => Assert.True(TestData.NewAdmin(permissions: [new Permission("CHECK_IN")]).HasPermission("CHECK_IN"));
    [Fact] public void HasPermission_IsFalseForUngrantedCode() => Assert.False(TestData.NewAdmin(permissions: [new Permission("CHECK_IN")]).HasPermission("VIEW_ROOMS"));
    [Fact] public void HasPermission_IsFalseForNull() => Assert.False(TestData.NewAdmin(permissions: [new Permission("CHECK_IN")]).HasPermission(null));
    [Fact] public void HasPermission_IsCaseSensitive() => Assert.False(TestData.NewAdmin(permissions: [new Permission("CHECK_IN")]).HasPermission("check_in"));
    [Fact] public void HasPermission_IsFalseForEmptyCode() => Assert.False(TestData.NewAdmin(permissions: [new Permission("CHECK_IN")]).HasPermission(""));
    [Fact] public void HasPermission_IsFalseWhenNothingIsGranted() => Assert.False(TestData.NewAdmin().HasPermission("CHECK_IN"));
    [Fact]
    public void HasPermission_ReflectsReplacement()
    {
        Admin admin = TestData.NewAdmin(permissions: [new Permission("OLD_ONE")]);
        admin.SetPermissions([new Permission("NEW_ONE")]);
        Assert.False(admin.HasPermission("OLD_ONE"));
        Assert.True(admin.HasPermission("NEW_ONE"));
    }

    // ---- Deactivate / Activate -------------------------------------------------------------------------------------
    [Fact] public void Deactivate_MarksTheAccountInactive() { Admin admin = TestData.NewAdmin(); admin.Deactivate(); Assert.False(admin.IsActive); }
    [Fact] public void Deactivate_IsIdempotent() { Admin admin = TestData.NewAdmin(); admin.Deactivate(); admin.Deactivate(); Assert.False(admin.IsActive); }
    [Fact] public void Deactivate_KeepsPermissionsForAudit() { Admin admin = TestData.NewAdmin(permissions: [new Permission("A_ONE")]); admin.Deactivate(); Assert.True(admin.HasPermission("A_ONE")); }
    [Fact] public void Deactivate_KeepsTheProfile() { Admin admin = TestData.NewAdmin(); admin.Deactivate(); Assert.Equal("Sara Admin", admin.FullName); }
    [Fact] public void Deactivate_ThenActivateRestoresAccess() { Admin admin = TestData.NewAdmin(); admin.Deactivate(); admin.Activate(); Assert.True(admin.IsActive); }
    [Fact] public void Activate_MarksTheAccountActive() { Admin admin = TestData.NewAdmin(isActive: false); admin.Activate(); Assert.True(admin.IsActive); }
    [Fact] public void Activate_IsIdempotent() { Admin admin = TestData.NewAdmin(); admin.Activate(); admin.Activate(); Assert.True(admin.IsActive); }
    [Fact] public void Activate_KeepsTheProfile() { Admin admin = TestData.NewAdmin(isActive: false); admin.Activate(); Assert.Equal("admin.sara", admin.Username); }
    [Fact] public void Activate_DoesNotChangeThePassword() { Admin admin = TestData.NewAdmin(isActive: false); admin.Activate(); Assert.True(admin.VerifyPassword(TestData.ValidPassword)); }
    [Fact] public void Activate_DoesNotAddPermissions() { Admin admin = TestData.NewAdmin(isActive: false); admin.Activate(); Assert.Empty(admin.Permissions); }

    // ---- SetPermissions --------------------------------------------------------------------------------------------
    [Fact]
    public void SetPermissions_ReplacesTheWholeSet()
    {
        Admin admin = TestData.NewAdmin(permissions: [new Permission("A_ONE")]);
        admin.SetPermissions([new Permission("B_TWO"), new Permission("C_THREE")]);
        Assert.Equal(2, admin.Permissions.Count);
        Assert.False(admin.HasPermission("A_ONE"));
    }
    [Fact] public void SetPermissions_EmptyClearsEverything() { Admin admin = TestData.NewAdmin(permissions: [new Permission("A_ONE")]); admin.SetPermissions([]); Assert.Empty(admin.Permissions); }
    [Fact] public void SetPermissions_CollapsesDuplicates() { Admin admin = TestData.NewAdmin(); admin.SetPermissions([new Permission("A_ONE"), new Permission("A_ONE", "again")]); Assert.Equal(1, admin.Permissions.Count); }
    [Fact] public void SetPermissions_RejectsNullCollection() => Assert.Throws<ArgumentNullException>(() => TestData.NewAdmin().SetPermissions(null!));
    [Fact]
    public void SetPermissions_NullElementLeavesExistingPermissionsUntouched()
    {
        Admin admin = TestData.NewAdmin(permissions: [new Permission("A_ONE")]);
        Assert.Equal("permissions", TestData.ValidationParameter(() => admin.SetPermissions([new Permission("B_TWO"), null!])));
        Assert.True(admin.HasPermission("A_ONE"));
        Assert.False(admin.HasPermission("B_TWO"));
    }
    [Fact]
    public void SetPermissions_AcceptsItsOwnCurrentView()
    {
        Admin admin = TestData.NewAdmin(permissions: [new Permission("A_ONE"), new Permission("B_TWO")]);
        admin.SetPermissions(admin.Permissions);
        Assert.Equal(2, admin.Permissions.Count);
    }
    [Fact] public void SetPermissions_AcceptsALazyEnumerable() { Admin admin = TestData.NewAdmin(); admin.SetPermissions(new[] { "A_ONE", "B_TWO" }.Select(code => new Permission(code))); Assert.Equal(2, admin.Permissions.Count); }
    [Fact] public void SetPermissions_AllCataloguedPermissionsCanBeGranted() { Admin admin = TestData.NewAdmin(); admin.SetPermissions(PermissionCodes.All.Select(code => new Permission(code))); Assert.Equal(6, admin.Permissions.Count); }

    // ---- Permissions (exposed view) -------------------------------------------------------------------------------
    [Fact] public void Permissions_IsEmptyByDefault() => Assert.Empty(TestData.NewAdmin().Permissions);
    [Fact] public void Permissions_CannotBeCastBackToAMutableSet() => Assert.False(TestData.NewAdmin(permissions: [new Permission("A_ONE")]).Permissions is ISet<Permission>);
    [Fact]
    public void Permissions_AnExposedSnapshotDoesNotChangeLater()
    {
        Admin admin = TestData.NewAdmin(permissions: [new Permission("A_ONE")]);
        IReadOnlyCollection<Permission> before = admin.Permissions;
        admin.SetPermissions([new Permission("B_TWO"), new Permission("C_THREE")]);
        Assert.Equal(1, before.Count);
    }
    [Fact] public void Permissions_ContainsWhatWasGranted() => Assert.Contains(new Permission("A_ONE"), TestData.NewAdmin(permissions: [new Permission("A_ONE")]).Permissions);
    [Fact] public void Permissions_CountMatchesDistinctGrants() => Assert.Equal(2, TestData.NewAdmin(permissions: [new Permission("A_ONE"), new Permission("B_TWO"), new Permission("A_ONE")]).Permissions.Count);

    // ---- UpdateProfile ---------------------------------------------------------------------------------------------
    [Fact] public void UpdateProfile_ChangesNameAndEmail() { Admin admin = TestData.NewAdmin(); admin.UpdateProfile("Sara B.", "sb@college.edu"); Assert.Equal("Sara B.", admin.FullName); Assert.Equal("sb@college.edu", admin.Email); }
    [Fact] public void UpdateProfile_NullEmailClearsIt() { Admin admin = TestData.NewAdmin(); admin.UpdateProfile("Sara", null); Assert.Null(admin.Email); }
    [Fact] public void UpdateProfile_TrimsValues() { Admin admin = TestData.NewAdmin(); admin.UpdateProfile("  Sara  ", "  s@c.edu "); Assert.Equal("Sara", admin.FullName); Assert.Equal("s@c.edu", admin.Email); }
    [Fact]
    public void UpdateProfile_InvalidNameChangesNothing()
    {
        Admin admin = TestData.NewAdmin();
        Assert.Equal("fullName", TestData.ValidationParameter(() => admin.UpdateProfile("   ", "new@college.edu")));
        Assert.Equal("Sara Admin", admin.FullName);
        Assert.Equal("sara@college.edu", admin.Email);
    }
    [Fact]
    public void UpdateProfile_InvalidEmailChangesNothing()
    {
        Admin admin = TestData.NewAdmin();
        Assert.Equal("email", TestData.ValidationParameter(() => admin.UpdateProfile("New Name", "not-an-email")));
        Assert.Equal("Sara Admin", admin.FullName);
        Assert.Equal("sara@college.edu", admin.Email);
    }
    [Fact] public void UpdateProfile_DoesNotTouchTheUsername() { Admin admin = TestData.NewAdmin(); admin.UpdateProfile("Other", null); Assert.Equal("admin.sara", admin.Username); }
    [Fact] public void UpdateProfile_AcceptsBoundaryLengthName() { Admin admin = TestData.NewAdmin(); admin.UpdateProfile(TestData.Repeat('x', 150), null); Assert.Equal(150, admin.FullName.Length); }
    [Fact] public void UpdateProfile_RejectsOverlongName() => Assert.Equal("fullName", TestData.ValidationParameter(() => TestData.NewAdmin().UpdateProfile(TestData.Repeat('x', 151), null)));

    // ---- ChangePassword --------------------------------------------------------------------------------------------
    [Fact] public void ChangePassword_ReplacesTheHash() { Admin admin = TestData.NewAdmin(); PasswordHash replacement = TestData.FastPasswordHash("Another-Pass-9"); admin.ChangePassword(replacement); Assert.Same(replacement, admin.PasswordHash); }
    [Fact]
    public void ChangePassword_NullIsRejectedAndKeepsTheOldHash()
    {
        Admin admin = TestData.NewAdmin();
        Assert.Equal("newPasswordHash", TestData.ValidationParameter(() => admin.ChangePassword(null!)));
        Assert.True(admin.VerifyPassword(TestData.ValidPassword));
    }
    [Fact] public void ChangePassword_AcceptsTheSameHashAgain() { Admin admin = TestData.NewAdmin(); admin.ChangePassword(admin.PasswordHash); Assert.True(admin.VerifyPassword(TestData.ValidPassword)); }
    [Fact] public void ChangePassword_OldPasswordStopsWorking() { Admin admin = TestData.NewAdmin(); admin.ChangePassword(TestData.FastPasswordHash("Another-Pass-9")); Assert.False(admin.VerifyPassword(TestData.ValidPassword)); }
    [Fact] public void ChangePassword_NewPasswordWorks() { Admin admin = TestData.NewAdmin(); admin.ChangePassword(TestData.FastPasswordHash("Another-Pass-9")); Assert.True(admin.VerifyPassword("Another-Pass-9")); }
}

public sealed class UserEnumTests
{
    [Theory]
    [InlineData(UserType.Instructor, 1)]
    [InlineData(UserType.Admin, 2)]
    public void UserEnum_UserTypeValuesMatchTheDatabaseMapping(UserType type, int expected) => Assert.Equal(expected, (int)type);

    [Theory]
    [InlineData(InstructorTitle.Doctor, 1)]
    [InlineData(InstructorTitle.TeachingAssistant, 2)]
    public void UserEnum_InstructorTitleValuesMatchTheDatabaseMapping(InstructorTitle title, int expected) => Assert.Equal(expected, (int)title);

    [Fact] public void UserEnum_ZeroIsNotAUserType() => Assert.False(Enum.IsDefined((UserType)0));
    [Fact] public void UserEnum_ZeroIsNotAnInstructorTitle() => Assert.False(Enum.IsDefined((InstructorTitle)0));
}
