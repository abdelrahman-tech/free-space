using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Application.Security;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Auth;

public sealed record AuthOptions(TimeSpan? TokenLifetime = null, int PasswordIterations = PasswordHash.DefaultIterations)
{
    public TimeSpan EffectiveTokenLifetime => TokenLifetime ?? TimeSpan.FromHours(8);
}

public sealed record LoginResult(string Token, DateTimeOffset ExpiresAt, User User);

public sealed record AuthenticatedSession(User User, Actor Actor, SessionTokenClaims Claims);

/// <summary>UC-1: sign in, sign out, resolve a token to a user and check permissions.</summary>
public sealed class AuthService
{
    private readonly IUserRepository _users;
    private readonly ISessionTokenService _tokens;
    private readonly ITokenRevocationStore _revocations;
    private readonly ILoginThrottle _throttle;
    private readonly ILoginThrottle? _accountThrottle;
    private readonly TimeProvider _clock;
    private readonly AuthOptions _options;
    private readonly Lazy<PasswordHash> _decoyHash;

    /// <param name="throttle">Counts failures per client address and username (or per username alone when no address is known).</param>
    /// <param name="accountThrottle">
    /// Optional account-wide ceiling across all clients, with a much higher limit and a short lock, so a distributed guessing campaign is
    /// still stopped without letting a single attacker lock a real user out for good (OWASP A07).
    /// </param>
    public AuthService(IUserRepository users, ISessionTokenService tokens, ITokenRevocationStore revocations,
        ILoginThrottle throttle, TimeProvider clock, AuthOptions? options = null, ILoginThrottle? accountThrottle = null)
    {
        _users = users;
        _tokens = tokens;
        _revocations = revocations;
        _throttle = throttle;
        _accountThrottle = accountThrottle;
        _clock = clock;
        _options = options ?? new AuthOptions();
        if (_options.PasswordIterations < PasswordHash.MinimumIterations)
            throw new DomainValidationException(nameof(options), $"PasswordIterations must be at least {PasswordHash.MinimumIterations}.");
        if (_options.EffectiveTokenLifetime <= TimeSpan.Zero || _options.EffectiveTokenLifetime > HmacSessionTokenService.MaximumLifetime)
            throw new DomainValidationException(nameof(options), "TokenLifetime must be positive and at most 24 hours.");
        // Verified against when the username is unknown, so unknown and known users take equally long to reject.
        _decoyHash = new Lazy<PasswordHash>(() => PasswordHash.Create("decoy-password-for-constant-time", _options.PasswordIterations));
    }

    /// <summary>Checks credentials and issues a session token, counting failures per username only. Prefer the overload that knows the client address.</summary>
    public Task<LoginResult> LoginAsync(string? username, string? password, CancellationToken cancellationToken)
        => LoginAsync(username, password, null, cancellationToken);

    /// <summary>
    /// Checks credentials and issues a session token. Every rejection looks identical to the caller. Failures are counted per
    /// <paramref name="clientAddress"/> and username, so one client's bad guesses never lock the real user out of their own account.
    /// </summary>
    public async Task<LoginResult> LoginAsync(string? username, string? password, string? clientAddress, CancellationToken cancellationToken)
    {
        string name = (username ?? string.Empty).Trim();
        // No real account has a longer name, so reject before the throttle can be made to remember an attacker-sized string.
        if (name.Length == 0 || name.Length > User.MaximumUsernameLength || string.IsNullOrEmpty(password))
            throw new AuthenticationFailedException();

        string clientKey = string.IsNullOrWhiteSpace(clientAddress) ? name : $"{clientAddress.Trim()}|{name}";
        TimeSpan? clientLock = _throttle.GetRemainingLock(clientKey);
        TimeSpan? accountLock = _accountThrottle?.GetRemainingLock(name);
        if (clientLock is not null || accountLock is not null)
            throw new TooManyAttemptsException(TimeSpan.FromTicks(Math.Max(clientLock?.Ticks ?? 0, accountLock?.Ticks ?? 0)));

        User? user = await _users.FindByUsernameAsync(name, cancellationToken);
        bool passwordMatches = (user?.PasswordHash ?? _decoyHash.Value).Verify(password);
        if (user is null || !passwordMatches || !user.IsActive)
        {
            _throttle.RecordFailure(clientKey);
            _accountThrottle?.RecordFailure(name);
            throw new AuthenticationFailedException();
        }

        _throttle.RecordSuccess(clientKey);   // deliberately not the account-wide counter: a victim's good sign-in must not erase an attacker's tally
        await UpgradeWeakHashAsync(user, password, cancellationToken);

        DateTimeOffset now = _clock.GetUtcNow();
        TimeSpan lifetime = _options.EffectiveTokenLifetime;
        return new LoginResult(_tokens.Issue(user.Id, now, lifetime), now + lifetime, user);
    }

    /// <summary>Revokes the token. Idempotent; garbage or expired tokens are ignored.</summary>
    public void Logout(string? token)
    {
        SessionTokenClaims? claims = _tokens.Validate(token, _clock.GetUtcNow());
        if (claims is not null)
            _revocations.Revoke(claims.TokenId, claims.ExpiresAt);
    }

    /// <summary>Resolves a token to a live, active user. Throws <see cref="AuthenticationFailedException"/> otherwise.</summary>
    public async Task<AuthenticatedSession> AuthenticateAsync(string? token, CancellationToken cancellationToken)
    {
        SessionTokenClaims claims = _tokens.Validate(token, _clock.GetUtcNow())
            ?? throw new AuthenticationFailedException("Your session is invalid or has expired.");
        if (_revocations.IsRevoked(claims))
            throw new AuthenticationFailedException("Your session is invalid or has expired.");

        User? user = await _users.FindByIdAsync(claims.UserId, cancellationToken);
        if (user is null || !user.IsActive)
            throw new AuthenticationFailedException("Your session is invalid or has expired.");
        return new AuthenticatedSession(user, Actor.From(user), claims);
    }

    /// <summary>True when an active user holds the permission.</summary>
    public bool Authorize(User user, string? permissionCode)
    {
        Guard.NotNull(user, nameof(user));
        return user.IsActive && user.HasPermission(permissionCode);
    }

    /// <summary>Changes the caller's password and signs out every session issued before this moment.</summary>
    public async Task ChangePasswordAsync(Guid userId, string? currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        User user = await _users.FindByIdAsync(userId, cancellationToken) ?? throw new NotFoundException("User not found.");
        if (!user.VerifyPassword(currentPassword))
            throw new AuthenticationFailedException("The current password is incorrect.");
        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
            throw new DomainValidationException(nameof(newPassword), "The new password must differ from the current one.");

        user.ChangePassword(PasswordHash.Create(newPassword, _options.PasswordIterations));
        await _users.UpdateAsync(user, cancellationToken);
        _revocations.RevokeAllIssuedUntil(user.Id, _clock.GetUtcNow());
    }

    private async Task UpgradeWeakHashAsync(User user, string password, CancellationToken cancellationToken)
    {
        if (!user.PasswordHash.NeedsRehash(_options.PasswordIterations)) return;
        PasswordHash upgraded;
        try { upgraded = PasswordHash.Create(password, _options.PasswordIterations); }
        catch (DomainValidationException) { return; } // legacy password that no longer meets today's policy: keep the old hash
        user.ChangePassword(upgraded);
        await _users.UpdateAsync(user, cancellationToken);
    }
}
