using FreeSpace.Application.Common;
using FreeSpace.Application.Occupancy;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Web.Security;

namespace FreeSpace.Web.Api.Endpoints;

internal static class OccupancyEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder checkIn = api.MapGroup("/checkin").AddEndpointFilter<SessionFilter>();

        checkIn.MapPost("/", async (CheckInRequest request, HttpContext http, OccupancyService service, CancellationToken cancellationToken) =>
        {
            Actor actor = http.Actor();
            OccupancySession session = await service.CheckInAsync(actor, request.QrToken, request.DeviceId, request.ChallengeId, request.Signature, cancellationToken);
            (OccupancySession Session, Room Room)? active = await service.GetActiveSessionAsync(actor, cancellationToken);
            return Results.Ok(Mapping.ToDto(session, active?.Room));
        });

        checkIn.MapGet("/current", async (HttpContext http, OccupancyService service, CancellationToken cancellationToken) =>
        {
            (OccupancySession Session, Room Room)? active = await service.GetActiveSessionAsync(http.Actor(), cancellationToken);
            return Results.Ok(new CurrentOccupancyDto(active is { } found ? Mapping.ToDto(found.Session, found.Room) : null));
        });

        api.MapPost("/checkout", async (HttpContext http, OccupancyService service, CancellationToken cancellationToken) =>
        {
            Actor actor = http.Actor();
            (OccupancySession Session, Room Room)? before = await service.GetActiveSessionAsync(actor, cancellationToken);
            OccupancySession closed = await service.CheckOutAsync(actor, cancellationToken);
            return Results.Ok(Mapping.ToDto(closed, before?.Room));
        }).AddEndpointFilter<SessionFilter>();
    }
}
