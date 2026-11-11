using FreeSpace.Web.Configuration;

namespace FreeSpace.Web.Security;

/// <summary>
/// The session token travels in an HttpOnly, SameSite=Strict cookie, so page scripts can never read it (XSS cannot steal the session)
/// and other sites cannot make the browser send it. Over HTTPS the <c>__Host-</c> prefix additionally pins it to this exact origin.
/// </summary>
public sealed class SessionCookie(FreeSpaceSettings settings)
{
    public string Name => settings.SecureCookies ? "__Host-fs_session" : "fs_session";

    public string? Read(HttpContext context) => context.Request.Cookies[Name];

    public void Write(HttpContext context, string token, DateTimeOffset expiresAt)
        => context.Response.Cookies.Append(Name, token, Options(expiresAt));

    public void Clear(HttpContext context) => context.Response.Cookies.Delete(Name, Options(null));

    private CookieOptions Options(DateTimeOffset? expiresAt) => new()
    {
        HttpOnly = true,
        Secure = settings.SecureCookies,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = expiresAt,
        IsEssential = true,
    };
}
