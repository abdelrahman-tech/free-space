using FreeSpace.Application.Common;

namespace FreeSpace.Web.Security;

/// <summary>
/// Cross-site request forgery defence for the JSON API, layered on top of the SameSite=Strict session cookie:
/// every state-changing request must carry a custom header (which a cross-origin page cannot add without a CORS preflight,
/// and this server answers none), and a browser-supplied <c>Origin</c> must be this very host.
/// </summary>
public sealed class CsrfGuardMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Requested-With";
    public const string HeaderValue = "FreeSpace";

    private static readonly HashSet<string> SafeMethods = new(StringComparer.OrdinalIgnoreCase) { "GET", "HEAD", "OPTIONS", "TRACE" };

    public Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) && !SafeMethods.Contains(context.Request.Method))
        {
            if (!string.Equals(context.Request.Headers[HeaderName], HeaderValue, StringComparison.Ordinal))
                throw new ForbiddenException($"State-changing requests must send the header {HeaderName}: {HeaderValue}.");

            if (context.Request.Headers.TryGetValue("Origin", out Microsoft.Extensions.Primitives.StringValues origin) && !IsSameHost(origin.ToString(), context.Request.Host))
                throw new ForbiddenException("Cross-origin requests are not allowed.");
        }
        return next(context);
    }

    private static bool IsSameHost(string origin, HostString host)
        => Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri)
           && string.Equals(uri.Authority, host.Value, StringComparison.OrdinalIgnoreCase);
}
