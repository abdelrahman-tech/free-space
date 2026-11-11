using System.Globalization;
using System.Threading.RateLimiting;
using FreeSpace.Web.Configuration;
using Microsoft.AspNetCore.RateLimiting;

namespace FreeSpace.Web.Security;

/// <summary>Per-client-address request limits: a tight one on sign-in (credential guessing) and a generous one on the whole API.</summary>
internal static class RateLimiting
{
    public const string LoginPolicy = "login";

    public static IServiceCollection AddFreeSpaceRateLimiting(this IServiceCollection services, FreeSpaceSettings settings)
        => services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (rejected, _) =>
            {
                HttpContext http = rejected.HttpContext;
                int retryAfterSeconds = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter) ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)) : 60;
                http.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests.",
                    detail: $"Slow down and try again in {retryAfterSeconds} second(s).").ExecuteAsync(http);
            };
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                    ? RateLimitPartition.GetFixedWindowLimiter(ClientKey(context), _ => PerMinute(settings.ApiRequestsPerMinute))
                    : RateLimitPartition.GetNoLimiter("static-files"));
            options.AddPolicy(LoginPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(ClientKey(context), _ => PerMinute(settings.LoginRequestsPerMinute)));
        });

    private static FixedWindowRateLimiterOptions PerMinute(int permits) => new()
    {
        PermitLimit = permits,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true,
    };

    private static string ClientKey(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
