using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Common;

public sealed class ActorTests
{
    private static Admin AdminWith(params string[] codes)
        => new(Guid.CreateVersion7(), "admin.one", "Ada Admin", null, PasswordHash.Create("Admin-Pass-123", PasswordHash.MinimumIterations), true,
            DateTimeOffset.UnixEpoch, null, codes.Select(code => new Permission(code)));

    private static Actor ActorWith(UserType type, params string[] codes) => new(Guid.CreateVersion7(), type, codes.ToHashSet(StringComparer.Ordinal));

    [Fact] public void From_CopiesIdentityTypeAndPermissionCodes() { Admin admin = AdminWith("MANAGE_USERS", "VIEW_ROOMS"); Actor actor = Actor.From(admin); Assert.Equal(admin.Id, actor.UserId); Assert.Equal(UserType.Admin, actor.UserType); Assert.Equal(2, actor.Permissions.Count); }
    [Fact] public void From_NullUser_Throws() => Assert.Equal("user", TestData.ValidationParameter(() => Actor.From(null!)));
    [Fact] public void From_UserWithoutPermissions_HasNone() => Assert.Empty(Actor.From(AdminWith()).Permissions);
    [Fact] public void From_IsASnapshot_LaterPermissionChangesDoNotLeakIn() { Admin admin = AdminWith("VIEW_ROOMS"); Actor actor = Actor.From(admin); admin.SetPermissions([new Permission("MANAGE_USERS")]); Assert.True(actor.Has("VIEW_ROOMS")); Assert.False(actor.Has("MANAGE_USERS")); }
    [Fact] public void From_PermissionLookupIsCaseSensitive() => Assert.False(Actor.From(AdminWith("VIEW_ROOMS")).Has("view_rooms"));

    [Fact] public void Has_GrantedCode_IsTrue() => Assert.True(ActorWith(UserType.Admin, "A").Has("A"));
    [Fact] public void Has_MissingCode_IsFalse() => Assert.False(ActorWith(UserType.Admin, "A").Has("B"));
    [Fact] public void Has_EmptyString_IsFalse() => Assert.False(ActorWith(UserType.Admin, "A").Has(""));
    [Fact] public void Has_PrefixOfAGrantedCode_IsFalse() => Assert.False(ActorWith(UserType.Admin, "VIEW_ROOMS").Has("VIEW"));
    [Fact] public void Has_ActorWithNoPermissions_IsFalse() => Assert.False(ActorWith(UserType.Admin).Has("A"));

    [Fact] public void Require_GrantedCode_DoesNotThrow() => ActorWith(UserType.Admin, "A").Require("A");
    [Fact] public void Require_MissingCode_ThrowsForbidden() => Assert.Throws<ForbiddenException>(() => ActorWith(UserType.Admin, "A").Require("B"));
    [Fact] public void Require_MessageNamesTheMissingPermission() => Assert.Contains("MANAGE_ROOMS", Assert.Throws<ForbiddenException>(() => ActorWith(UserType.Admin).Require("MANAGE_ROOMS")).Message);
    [Fact] public void Require_IsNotSatisfiedByBeingAnAdmin() => Assert.Throws<ForbiddenException>(() => ActorWith(UserType.Admin).Require("MANAGE_USERS"));
    [Fact] public void Require_NullCode_ThrowsForbidden() => Assert.Throws<ForbiddenException>(() => ActorWith(UserType.Admin, "A").Require(null!));

    [Fact] public void RequireUserType_MatchingType_DoesNotThrow() => ActorWith(UserType.Instructor).RequireUserType(UserType.Instructor);
    [Fact] public void RequireUserType_OtherType_ThrowsForbidden() => Assert.Throws<ForbiddenException>(() => ActorWith(UserType.Admin).RequireUserType(UserType.Instructor));
    [Fact] public void RequireUserType_MessageNamesTheExpectedType() => Assert.Contains("Instructor", Assert.Throws<ForbiddenException>(() => ActorWith(UserType.Admin).RequireUserType(UserType.Instructor)).Message);
    [Fact] public void RequireUserType_AdminCanBeRequired() => ActorWith(UserType.Admin).RequireUserType(UserType.Admin);
    [Fact] public void RequireUserType_InstructorIsNotAnAdmin() => Assert.Throws<ForbiddenException>(() => ActorWith(UserType.Instructor, "MANAGE_USERS").RequireUserType(UserType.Admin));
}

public sealed class ApplicationExceptionTests
{
    [Fact] public void NotFoundException_KeepsMessage() => Assert.Equal("gone", new NotFoundException("gone").Message);
    [Fact] public void NotFoundException_IsADomainException() => Assert.True(new NotFoundException("x") is DomainException);
    [Fact] public void NotFoundException_IsNotAConflict() => Assert.False((object)new NotFoundException("x") is InvalidStateException);
    [Fact] public void NotFoundException_CanBeCaughtAsDomainException() => Assert.Throws<NotFoundException>(() => throw new NotFoundException("x"));
    [Fact] public void NotFoundException_HasNoInnerException() => Assert.Null(new NotFoundException("x").InnerException);

    [Fact] public void ForbiddenException_KeepsMessage() => Assert.Equal("no", new ForbiddenException("no").Message);
    [Fact] public void ForbiddenException_IsADomainException() => Assert.True(new ForbiddenException("x") is DomainException);
    [Fact] public void ForbiddenException_IsNotNotFound() => Assert.False((object)new ForbiddenException("x") is NotFoundException);
    [Fact] public void ForbiddenException_EmptyMessage_IsAllowed() => Assert.Equal("", new ForbiddenException("").Message);
    [Fact] public void ForbiddenException_IsNotAConflict() => Assert.False((object)new ForbiddenException("x") is InvalidStateException);

    [Fact] public void AuthenticationFailedException_DefaultMessageIsGeneric() => Assert.Equal("Invalid username or password.", new AuthenticationFailedException().Message);
    [Fact] public void AuthenticationFailedException_DefaultMessageDoesNotRevealWhichPartWasWrong() { string message = new AuthenticationFailedException().Message.ToLowerInvariant(); Assert.False(message.Contains("not found") || message.Contains("unknown") || message.Contains("inactive")); }
    [Fact] public void AuthenticationFailedException_CustomMessage() => Assert.Equal("expired", new AuthenticationFailedException("expired").Message);
    [Fact] public void AuthenticationFailedException_IsADomainException() => Assert.True(new AuthenticationFailedException() is DomainException);
    [Fact] public void AuthenticationFailedException_IsNotForbidden() => Assert.False((object)new AuthenticationFailedException() is ForbiddenException);

    [Fact] public void ConflictException_KeepsMessage() => Assert.Equal("dup", new ConflictException("dup").Message);
    [Fact] public void ConflictException_IsAnInvalidStateException() => Assert.True(new ConflictException("x") is InvalidStateException);
    [Fact] public void ConflictException_IsADomainException() => Assert.True(new ConflictException("x") is DomainException);
    [Fact] public void ConflictException_IsNotARoomNotAvailable() => Assert.False((object)new ConflictException("x") is RoomNotAvailableException);
    [Fact] public void ConflictException_CanBeCaughtAsInvalidState() => Assert.Throws<ConflictException>(() => throw new ConflictException("x"));

    [Fact] public void TooManyAttemptsException_KeepsRetryAfter() => Assert.Equal(TimeSpan.FromMinutes(7), new TooManyAttemptsException(TimeSpan.FromMinutes(7)).RetryAfter);
    [Fact] public void TooManyAttemptsException_MessageRoundsUpToWholeMinutes() => Assert.Contains("8 minute", new TooManyAttemptsException(TimeSpan.FromSeconds(421)).Message);
    [Fact] public void TooManyAttemptsException_SubMinuteWaitSaysOneMinute() => Assert.Contains("1 minute", new TooManyAttemptsException(TimeSpan.FromSeconds(1)).Message);
    [Fact] public void TooManyAttemptsException_IsADomainException() => Assert.True(new TooManyAttemptsException(TimeSpan.FromMinutes(1)) is DomainException);
    [Fact] public void TooManyAttemptsException_ExactMinuteIsNotRoundedUp() => Assert.Contains("3 minute", new TooManyAttemptsException(TimeSpan.FromMinutes(3)).Message);
}
