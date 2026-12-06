using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Web.Security;

namespace FreeSpace.Web.Api.Endpoints;

internal static class AuthEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder auth = api.MapGroup("/auth");

        auth.MapPost("/login", async (LoginRequest request, AuthService service, SessionCookie cookie, AuditLog audit, HttpContext http, CancellationToken cancellationToken) =>
        {
            string? address = ClientAddress.Of(http);
            LoginResult result;
            try
            {
                result = await service.LoginAsync(request.Username, request.Password, address, cancellationToken);
            }
            catch (AuthenticationFailedException)
            {
                audit.LoginFailed(request.Username, address);
                http.Items[AuditMiddleware.AlreadyAuditedKey] = true;
                throw;
            }
            catch (TooManyAttemptsException)
            {
                audit.LoginRefused(request.Username, address);
                http.Items[AuditMiddleware.AlreadyAuditedKey] = true;
                throw;
            }
            audit.LoginSucceeded(result.User.Id, address);
            http.Items[AuditMiddleware.AlreadyAuditedKey] = true;
            cookie.Write(http, result.Token, result.ExpiresAt);
            return Results.Ok(new SessionDto(Mapping.ToDto(result.User), result.ExpiresAt));
        }).RequireRateLimiting(RateLimiting.LoginPolicy);

        // Sign-out never fails: an unknown or expired cookie is simply discarded.
        auth.MapPost("/logout", (AuthService service, SessionCookie cookie, HttpContext http) =>
        {
            service.Logout(cookie.Read(http));
            cookie.Clear(http);
            return Results.NoContent();
        });

        auth.MapGet("/me", (HttpContext http) =>
        {
            AuthenticatedSession session = http.Session();
            return Results.Ok(new SessionDto(Mapping.ToDto(session.User), session.Claims.ExpiresAt));
        }).AddEndpointFilter<SessionFilter>();

        // Changing the password signs every session out (including this one), so the client must sign in again.
        auth.MapPost("/change-password", async (ChangePasswordRequest request, AuthService service, SessionCookie cookie, HttpContext http, CancellationToken cancellationToken) =>
        {
            try
            {
                await service.ChangePasswordAsync(http.Session().User.Id, request.CurrentPassword, request.NewPassword ?? string.Empty, cancellationToken);
            }
            catch (AuthenticationFailedException wrongPassword)
            {
                // A wrong current password is a form error, not an expired session: answering 401 would bounce the user to the sign-in page.
                throw new DomainValidationException("currentPassword", wrongPassword.Message);
            }
            cookie.Clear(http);
            return Results.NoContent();
        }).AddEndpointFilter<SessionFilter>();
    }
}
