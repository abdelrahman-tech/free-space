using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class PermissionTests
{
    // ---- Constructor -----------------------------------------------------------------------------------------------
    [Fact] public void Constructor_AcceptsAWellFormedCode() => Assert.Equal("CHECK_IN", new Permission("CHECK_IN").Code);
    [Fact] public void Constructor_DescriptionIsOptional() => Assert.Null(new Permission("VIEW_ROOMS").Description);
    [Fact] public void Constructor_TrimsTheCode() => Assert.Equal("CHECK_IN", new Permission("  CHECK_IN  ").Code);
    [Theory]
    [InlineData("check_in")]
    [InlineData("1ST_PLACE")]
    [InlineData("_HIDDEN")]
    [InlineData("CHECK-IN")]
    public void Constructor_RejectsMalformedCodes(string code) => Assert.Equal("code", TestData.ValidationParameter(() => new Permission(code)));
    [Fact] public void Constructor_AcceptsFiftyCharacterCode() => Assert.Equal(50, new Permission("A" + TestData.Repeat('B', 49)).Code.Length);
    [Fact] public void Constructor_RejectsFiftyOneCharacterCode() => Assert.Equal("code", TestData.ValidationParameter(() => new Permission("A" + TestData.Repeat('B', 50))));
    [Fact] public void Constructor_RejectsDescriptionOver255Characters() => Assert.Equal("description", TestData.ValidationParameter(() => new Permission("OK", TestData.Repeat('d', 256))));

    // ---- Equals ----------------------------------------------------------------------------------------------------
    [Fact] public void Equals_IsTrueForTheSameCode() => Assert.True(new Permission("A").Equals(new Permission("A")));
    [Fact] public void Equals_IgnoresDescription() => Assert.True(new Permission("A", "first").Equals(new Permission("A", "second")));
    [Fact] public void Equals_IsFalseForDifferentCodes() => Assert.False(new Permission("A").Equals(new Permission("B")));
    [Fact] public void Equals_IsFalseForNull() => Assert.False(new Permission("A").Equals((Permission?)null));
    [Fact] public void Equals_IsReflexive() { Permission permission = new("A"); Assert.True(permission.Equals(permission)); }
    [Fact] public void Equals_ObjectOverloadRejectsOtherTypes() => Assert.False(new Permission("A").Equals("A"));
    [Fact] public void Equals_ObjectOverloadAcceptsEqualPermission() => Assert.True(new Permission("A").Equals((object)new Permission("A")));

    // ---- GetHashCode -----------------------------------------------------------------------------------------------
    [Fact] public void GetHashCode_IsEqualForEqualPermissions() => Assert.Equal(new Permission("A", "x").GetHashCode(), new Permission("A", "y").GetHashCode());
    [Fact] public void GetHashCode_IsStableAcrossCalls() { Permission permission = new("A"); Assert.Equal(permission.GetHashCode(), permission.GetHashCode()); }
    [Fact] public void GetHashCode_DiffersForDifferentCodes() => Assert.NotEqual(new Permission("A").GetHashCode(), new Permission("B").GetHashCode());
    [Fact] public void GetHashCode_LetsHashSetCollapseDuplicates() => Assert.Equal(1, new HashSet<Permission> { new("A", "x"), new("A", "y") }.Count);
    [Fact] public void GetHashCode_LetsDictionaryFindByEqualKey() => Assert.Equal(5, new Dictionary<Permission, int> { [new Permission("A")] = 5 }[new Permission("A", "other")]);

    // ---- ToString --------------------------------------------------------------------------------------------------
    [Fact] public void ToString_ReturnsTheCode() => Assert.Equal("CHECK_IN", new Permission("CHECK_IN").ToString());
    [Fact] public void ToString_IgnoresTheDescription() => Assert.Equal("A", new Permission("A", "long description").ToString());
    [Fact] public void ToString_MatchesTheCodeProperty() { Permission permission = new("MANAGE_USERS"); Assert.Equal(permission.Code, permission.ToString()); }
    [Fact] public void ToString_WorksInStringInterpolation() => Assert.Equal("has VIEW_ROOMS", $"has {new Permission("VIEW_ROOMS")}");
    [Fact] public void ToString_ReturnsTheTrimmedCode() => Assert.Equal("A", new Permission(" A ").ToString());
}

public sealed class PermissionCodesTests
{
    [Theory]
    [InlineData(PermissionCodes.ViewRooms, "VIEW_ROOMS")]
    [InlineData(PermissionCodes.CheckIn, "CHECK_IN")]
    [InlineData(PermissionCodes.ManageUsers, "MANAGE_USERS")]
    [InlineData(PermissionCodes.ManageDevices, "MANAGE_DEVICES")]
    [InlineData(PermissionCodes.ManageRooms, "MANAGE_ROOMS")]
    [InlineData(PermissionCodes.ViewReports, "VIEW_REPORTS")]
    public void Catalog_ConstantMatchesTheSeededDatabaseCode(string constant, string seeded) => Assert.Equal(seeded, constant);

    [Fact] public void Catalog_AllContainsExactlySixDistinctCodes() => Assert.Equal(6, PermissionCodes.All.Distinct().Count());
    [Fact] public void Catalog_InstructorDefaultsAreASubsetOfAll() => Assert.All(PermissionCodes.InstructorDefaults, code => Assert.Contains(code, PermissionCodes.All));
    [Fact] public void Catalog_InstructorsCannotManageAnything() => Assert.All(PermissionCodes.InstructorDefaults, code => Assert.False(code.StartsWith("MANAGE_", StringComparison.Ordinal)));
    [Fact] public void Catalog_EveryCodeIsAValidPermission() => Assert.All(PermissionCodes.All, code => Assert.Equal(code, new Permission(code).Code));
}
