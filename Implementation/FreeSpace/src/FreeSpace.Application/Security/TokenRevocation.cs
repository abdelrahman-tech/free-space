using System.Collections.Concurrent;

namespace FreeSpace.Application.Security;

public interface ITokenRevocationStore
{
    /// <summary>Blocks one token (logout) until it would have expired anyway.</summary>
    void Revoke(Guid tokenId, DateTimeOffset expiresAt);

    /// <summary>Blocks every token of the user issued at or before <paramref name="cutoff"/> (password change/reset).</summary>
    void RevokeAllIssuedUntil(Guid userId, DateTimeOffset cutoff);

    bool IsRevoked(SessionTokenClaims claims);
}

/// <summary>Process-local revocation list. Entries disappear once their token has expired.</summary>
public sealed class InMemoryTokenRevocationStore(TimeProvider clock) : ITokenRevocationStore
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _revokedTokens = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _userCutoffs = new();

    public int TrackedTokenCount => _revokedTokens.Count;

    public void Revoke(Guid tokenId, DateTimeOffset expiresAt)
    {
        _revokedTokens[tokenId] = expiresAt;
        PruneExpired();
    }

    public void RevokeAllIssuedUntil(Guid userId, DateTimeOffset cutoff)
        => _userCutoffs.AddOrUpdate(userId, cutoff, (_, existing) => existing > cutoff ? existing : cutoff);

    public bool IsRevoked(SessionTokenClaims claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        return _revokedTokens.ContainsKey(claims.TokenId)
               || (_userCutoffs.TryGetValue(claims.UserId, out DateTimeOffset cutoff) && claims.IssuedAt <= cutoff);
    }

    private void PruneExpired()
    {
        DateTimeOffset now = clock.GetUtcNow();
        foreach ((Guid tokenId, DateTimeOffset expiresAt) in _revokedTokens)
            if (expiresAt <= now) _revokedTokens.TryRemove(tokenId, out _);
    }
}
