using System.Diagnostics;
using System.Text.Json;
using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Auth;
using FreeSpace.Domain.Users;
using FreeSpace.Web.Security;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace FreeSpace.Web.Api.Endpoints;

/// <summary>Counts open live streams so a flood of connections cannot exhaust the server.</summary>
public sealed class LiveStreamLimiter(int maximum)
{
    private int _open;

    public int Open => Volatile.Read(ref _open);

    public bool TryEnter()
    {
        if (Interlocked.Increment(ref _open) <= maximum) return true;
        Interlocked.Decrement(ref _open);
        return false;
    }

    public void Leave() => Interlocked.Decrement(ref _open);
}

/// <summary>How long a live stream may run between two checks that its viewer is still signed in and allowed to watch.</summary>
public sealed record LiveStreamTiming(TimeSpan RecheckInterval);

internal static class StreamEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        // Server-Sent Events: the browser reconnects on its own, proxies see regular traffic thanks to the heartbeat,
        // and every room change reaches an open board within milliseconds (NFR-1: well under the 2 s budget).
        api.MapGet("/stream/rooms", async (HttpContext http, IRoomStatusPublisher publisher, LiveStreamLimiter limiter, LiveStreamTiming timing,
            AuthService auth, SessionCookie cookie, IOptions<JsonOptions> json, IHostApplicationLifetime lifetime, CancellationToken requestAborted) =>
        {
            http.Actor().Require(PermissionCodes.ViewRooms);
            if (!limiter.TryEnter())
            {
                http.Response.Headers.RetryAfter = "5";
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Too many live connections.",
                    detail: "The server is at its live-connection limit. The page will retry automatically.");
            }

            // An event stream never ends on its own, so without this link a shutdown would wait out the host's whole grace
            // period (30 s by default) for every open dashboard. Ending the stream lets the browser reconnect to the next instance.
            using CancellationTokenSource streamLifetime = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, lifetime.ApplicationStopping);
            CancellationToken cancellationToken = streamLifetime.Token;
            try
            {
                http.Response.Headers.ContentType = "text/event-stream";
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["X-Accel-Buffering"] = "no";
                await WriteAsync(http, "retry: 3000\nevent: ready\ndata: {}\n\n", cancellationToken);

                await using IRoomStatusSubscription subscription = publisher.Subscribe(Guid.NewGuid().ToString("N"));
                await using IAsyncEnumerator<RoomStatusChanged> events = subscription.ReadAllAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
                Task<bool>? pending = null;
                long lastCheck = Stopwatch.GetTimestamp();
                while (!cancellationToken.IsCancellationRequested)
                {
                    pending ??= events.MoveNextAsync().AsTask();
                    using CancellationTokenSource heartbeatTimer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    Task heartbeat = Task.Delay(timing.RecheckInterval, heartbeatTimer.Token);
                    Task finished = await Task.WhenAny(pending, heartbeat);
                    if (finished == pending)
                    {
                        await heartbeatTimer.CancelAsync();
                        if (!await pending) break;                 // publisher completed this subscription (e.g. replaced)
                        RoomStatusChanged change = events.Current;
                        pending = null;
                        // A busy board restarts the idle timer with every event, so the recheck is also driven by the clock:
                        // a viewer who is no longer allowed to watch never receives another event.
                        if (Stopwatch.GetElapsedTime(lastCheck) >= timing.RecheckInterval)
                        {
                            if (!await StillAllowedAsync(http, auth, cookie, cancellationToken)) break;
                            lastCheck = Stopwatch.GetTimestamp();
                        }
                        await WriteAsync(http, $"event: room\ndata: {JsonSerializer.Serialize(Mapping.ToDto(change), json.Value.SerializerOptions)}\n\n", cancellationToken);
                    }
                    else
                    {
                        if (!await StillAllowedAsync(http, auth, cookie, cancellationToken)) break;
                        lastCheck = Stopwatch.GetTimestamp();
                        await WriteAsync(http, ": keep-alive\n\n", cancellationToken);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Browser closed the page or lost connectivity: normal end of a stream.
            }
            finally
            {
                limiter.Leave();
            }
            return Results.Empty;
        }).AddEndpointFilter<SessionFilter>();
    }

    /// <summary>
    /// Re-runs the sign-in checks (signature, expiry, revocation, account still active, permissions as they are now) against the cookie the
    /// stream was opened with. Fails closed: any problem, including a database fault, ends the stream and the browser reconnects to get a proper answer.
    /// </summary>
    private static async Task<bool> StillAllowedAsync(HttpContext http, AuthService auth, SessionCookie cookie, CancellationToken cancellationToken)
    {
        try
        {
            AuthenticatedSession session = await auth.AuthenticateAsync(cookie.Read(http), cancellationToken);
            return session.Actor.Has(PermissionCodes.ViewRooms);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task WriteAsync(HttpContext http, string text, CancellationToken cancellationToken)
    {
        await http.Response.WriteAsync(text, cancellationToken);
        await http.Response.Body.FlushAsync(cancellationToken);
    }
}
