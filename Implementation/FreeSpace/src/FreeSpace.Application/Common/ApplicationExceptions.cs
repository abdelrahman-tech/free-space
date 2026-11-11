using FreeSpace.Domain.Common;

namespace FreeSpace.Application.Common;

/// <summary>The requested entity does not exist (HTTP 404).</summary>
public sealed class NotFoundException(string message) : DomainException(message);

/// <summary>The caller is known but not allowed to do this (HTTP 403).</summary>
public sealed class ForbiddenException(string message) : DomainException(message);

/// <summary>Credentials or session token were rejected (HTTP 401). The message is deliberately generic.</summary>
public sealed class AuthenticationFailedException(string message = "Invalid username or password.") : DomainException(message);

/// <summary>The request conflicts with existing data, e.g. a duplicate username or room code (HTTP 409).</summary>
public sealed class ConflictException(string message) : InvalidStateException(message);

/// <summary>Too many failed sign-in attempts; the caller must wait <see cref="RetryAfter"/> (HTTP 429).</summary>
public sealed class TooManyAttemptsException(TimeSpan retryAfter)
    : DomainException($"Too many failed attempts. Try again in {Math.Ceiling(retryAfter.TotalMinutes):0} minute(s).")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}
