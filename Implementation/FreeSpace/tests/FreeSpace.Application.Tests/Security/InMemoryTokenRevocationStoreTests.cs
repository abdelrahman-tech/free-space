using FreeSpace.Application.Security;
using FreeSpace.Application.Tests.Fakes;
using FreeSpace.TestKit;

namespace FreeSpace.Application.Tests.Security;

public sealed class InMemoryTokenRevocationStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly ManualTimeProvider _clock = new(Now);
    private readonly InMemoryTokenRevocationStore _store;

    public InMemoryTokenRevocationStoreTests() => _store = new InMemoryTokenRevocationStore(_clock);

    private static SessionTokenClaims Claims(Guid? user = null, DateTimeOffset? issuedAt = null)
        => new(user ?? Guid.CreateVersion7(), Guid.CreateVersion7(), issuedAt ?? Now, Now.AddHours(8));

    [Fact] public void Revoke_MakesThatTokenRevoked() { SessionTokenClaims claims = Claims(); _store.Revoke(claims.TokenId, claims.ExpiresAt); Assert.True(_store.IsRevoked(claims)); }
    [Fact] public void Revoke_DoesNotAffectOtherTokensOfTheSameUser() { SessionTokenClaims first = Claims(); SessionTokenClaims second = Claims(first.UserId); _store.Revoke(first.TokenId, first.ExpiresAt); Assert.False(_store.IsRevoked(second)); }
    [Fact] public void Revoke_Twice_IsHarmless() { SessionTokenClaims claims = Claims(); _store.Revoke(claims.TokenId, claims.ExpiresAt); _store.Revoke(claims.TokenId, claims.ExpiresAt); Assert.True(_store.IsRevoked(claims)); }
    [Fact]
    public void Revoke_PrunesEntriesWhoseTokensHaveExpired()
    {
        _store.Revoke(Guid.CreateVersion7(), Now.AddMinutes(5));
        _clock.Advance(TimeSpan.FromMinutes(6));
        _store.Revoke(Guid.CreateVersion7(), Now.AddHours(8));
        Assert.Equal(1, _store.TrackedTokenCount);
    }
    [Fact] public void Revoke_EntryExpiringExactlyNow_IsPruned() { _store.Revoke(Guid.CreateVersion7(), Now); _store.Revoke(Guid.CreateVersion7(), Now.AddHours(1)); Assert.Equal(1, _store.TrackedTokenCount); }

    [Fact] public void RevokeAllIssuedUntil_RevokesEarlierTokens() { SessionTokenClaims old = Claims(issuedAt: Now.AddMinutes(-5)); _store.RevokeAllIssuedUntil(old.UserId, Now); Assert.True(_store.IsRevoked(old)); }
    [Fact] public void RevokeAllIssuedUntil_TokenIssuedExactlyAtTheCutoff_IsRevoked() { SessionTokenClaims claims = Claims(issuedAt: Now); _store.RevokeAllIssuedUntil(claims.UserId, Now); Assert.True(_store.IsRevoked(claims)); }
    [Fact] public void RevokeAllIssuedUntil_TokenIssuedAMillisecondLater_StaysValid() { SessionTokenClaims claims = Claims(issuedAt: Now.AddMilliseconds(1)); _store.RevokeAllIssuedUntil(claims.UserId, Now); Assert.False(_store.IsRevoked(claims)); }
    [Fact] public void RevokeAllIssuedUntil_SameSecondReloginAfterPasswordChange_IsNotRevoked()
    {
        Guid user = Guid.CreateVersion7();
        _store.RevokeAllIssuedUntil(user, Now.AddMilliseconds(500));
        Assert.False(_store.IsRevoked(Claims(user, Now.AddMilliseconds(900)))); // the bug second-granularity tokens would have
    }
    [Fact] public void RevokeAllIssuedUntil_OtherUsersAreUnaffected() { SessionTokenClaims other = Claims(issuedAt: Now.AddMinutes(-5)); _store.RevokeAllIssuedUntil(Guid.CreateVersion7(), Now); Assert.False(_store.IsRevoked(other)); }
    [Fact]
    public void RevokeAllIssuedUntil_OlderCutoffCannotLowerAnEarlierOne()
    {
        SessionTokenClaims claims = Claims(issuedAt: Now.AddMinutes(-1));
        _store.RevokeAllIssuedUntil(claims.UserId, Now);
        _store.RevokeAllIssuedUntil(claims.UserId, Now.AddMinutes(-10));
        Assert.True(_store.IsRevoked(claims));
    }

    [Fact] public void IsRevoked_UnknownToken_IsFalse() => Assert.False(_store.IsRevoked(Claims()));
    [Fact] public void IsRevoked_NullClaims_Throws() => Assert.Throws<ArgumentNullException>(() => _store.IsRevoked(null!));
    [Fact] public void IsRevoked_EitherRuleIsEnough() { SessionTokenClaims claims = Claims(issuedAt: Now.AddMinutes(1)); _store.Revoke(claims.TokenId, claims.ExpiresAt); _store.RevokeAllIssuedUntil(claims.UserId, Now); Assert.True(_store.IsRevoked(claims)); }
    [Fact] public void IsRevoked_ReflectsRevocationsMadeAfterTheFirstCheck() { SessionTokenClaims claims = Claims(); Assert.False(_store.IsRevoked(claims)); _store.Revoke(claims.TokenId, claims.ExpiresAt); Assert.True(_store.IsRevoked(claims)); }
    [Fact] public void IsRevoked_TokenWithEmptyUserGuid_IsFalse() => Assert.False(_store.IsRevoked(new SessionTokenClaims(Guid.Empty, Guid.CreateVersion7(), Now, Now.AddHours(1))));
}
