using FreeSpace.Application.Auth;

namespace FreeSpace.Web.Security;

/// <summary>
/// Writes the audit trail for the API after the response is decided: every refusal (401/403/429) and every successful state-changing
/// request, with the user and the target. Plain reads are not logged. Sign-in events carry the attempted username, so the login
/// endpoint records those itself and marks the request as already audited.
/// </summary>
public sealed class AuditMiddleware(RequestDelegate next, AuditLog audit)
{
    internal const string AlreadyAuditedKey = "FreeSpace.Audited";

    private static readonly HashSet<string> SafeMethods = new(StringComparer.OrdinalIgnoreCase) { "GET", "HEAD", "OPTIONS", "TRACE" };

    public async Task InvokeAsync(HttpContext context)
    {
        await next(context);
        if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)) return;
        if (context.Items.ContainsKey(AlreadyAuditedKey)) return;
        if ((context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText is not { } route) return; // unknown paths (scanner noise) have no route

        int status = context.Response.StatusCode;
        Guid? userId = (context.Items[SessionFilter.ItemKey] as AuthenticatedSession)?.User.Id;
        string? address = ClientAddress.Of(context);
        if (status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status429TooManyRequests)
            audit.RequestRefused(context.Request.Method, route, status, userId, address);
        else if (status is >= 200 and < 300 && userId is { } actor && !SafeMethods.Contains(context.Request.Method))
        {
            Guid? target = context.Request.RouteValues.TryGetValue("id", out object? raw) && Guid.TryParse(raw?.ToString(), out Guid parsed) ? parsed : null;
            audit.Changed(context.Request.Method, route, status, actor, target, address);
        }
    }
}
