using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Rooms;
using FreeSpace.Domain.Rooms;
using FreeSpace.Web.Security;

namespace FreeSpace.Web.Api.Endpoints;

internal static class RoomEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder rooms = api.MapGroup("/rooms").AddEndpointFilter<SessionFilter>();

        rooms.MapGet("/", async (HttpContext http, RoomService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListRoomsAsync(http.Actor(), cancellationToken)).Select(Mapping.ToDto)));

        rooms.MapGet("/available", async (HttpContext http, RoomService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListAvailableRoomsAsync(http.Actor(), cancellationToken)).Select(Mapping.ToDto)));

        rooms.MapPost("/", async (RoomRequest request, HttpContext http, RoomService service, CancellationToken cancellationToken) =>
        {
            Room room = await service.CreateRoomAsync(http.Actor(), ToData(request), cancellationToken);
            return Results.Created($"/api/rooms/{room.Id}", Mapping.ToDto(room));
        });

        rooms.MapGet("/{id:guid}", async (Guid id, HttpContext http, RoomService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.GetRoomAsync(http.Actor(), id, cancellationToken))));

        rooms.MapPut("/{id:guid}", async (Guid id, RoomRequest request, HttpContext http, RoomService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.UpdateRoomAsync(http.Actor(), id, ToData(request), cancellationToken))));

        rooms.MapDelete("/{id:guid}", async (Guid id, HttpContext http, RoomService service, CancellationToken cancellationToken) =>
        {
            await service.DeleteRoomAsync(http.Actor(), id, cancellationToken);
            return Results.NoContent();
        });

        rooms.MapPost("/{id:guid}/qr", async (Guid id, HttpContext http, RoomService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.RegenerateQrCodeAsync(http.Actor(), id, cancellationToken))));

        rooms.MapDelete("/{id:guid}/qr", async (Guid id, HttpContext http, RoomService service, CancellationToken cancellationToken) =>
        {
            await service.DeactivateQrCodeAsync(http.Actor(), id, cancellationToken);
            return Results.NoContent();
        });

        rooms.MapGet("/{id:guid}/qr.svg", async (Guid id, HttpContext http, RoomService service, CancellationToken cancellationToken) =>
        {
            string svg = await service.GetQrImageAsync(http.Actor(), id, cancellationToken);
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            return Results.Text(svg, "image/svg+xml");
        });
    }

    private static RoomData ToData(RoomRequest request)
        => new(request.RoomType, request.Code!, request.Building!, request.Floor, request.Capacity, request.DefaultDurationMinutes, request.IsAmphitheater, request.LabType);
}
