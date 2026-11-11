using FreeSpace.Application.Auth;
using FreeSpace.Application.Common;

namespace FreeSpace.Web.Security;

/// <summary>Endpoint filter that resolves the session cookie to a live, active user before the handler runs.</summary>
public sealed class SessionFilter(AuthService auth, SessionCookie cookie) : IEndpointFilter
{
    internal const string ItemKey = "FreeSpace.Session";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpContext http = context.HttpContext;
        try
        {
            http.Items[ItemKey] = await auth.AuthenticateAsync(cookie.Read(http), http.RequestAborted);
        }
        catch (AuthenticationFailedException)
        {
            cookie.Clear(http); // a dead cookie is pointless; drop it so the browser stops sending it
            throw;
        }
        return await next(context);
    }
}

internal static class SessionHttpContextExtensions
{
    public static AuthenticatedSession Session(this HttpContext context)
        => context.Items[SessionFilter.ItemKey] as AuthenticatedSession
           ?? throw new InvalidOperationException("The endpoint is missing SessionFilter.");

    public static Actor Actor(this HttpContext context) => context.Session().Actor;
}
