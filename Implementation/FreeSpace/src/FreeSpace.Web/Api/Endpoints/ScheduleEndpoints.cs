using FreeSpace.Application.Rooms;
using FreeSpace.Web.Security;

namespace FreeSpace.Web.Api.Endpoints;

internal static class ScheduleEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder schedule = api.MapGroup("/schedule").AddEndpointFilter<SessionFilter>();

        schedule.MapGet("/", async (Guid? roomId, HttpContext http, ScheduleService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListSlotsAsync(http.Actor(), roomId, cancellationToken)).Select(Mapping.ToDto)));

        schedule.MapPost("/", async (ScheduleSlotRequest request, HttpContext http, ScheduleService service, CancellationToken cancellationToken) =>
        {
            var slot = await service.AddSlotAsync(http.Actor(),
                new ScheduleSlotData(request.RoomId, request.DayOfWeek, request.StartTime, request.EndTime, request.CourseCode, request.EffectiveFrom, request.EffectiveTo),
                cancellationToken);
            return Results.Created($"/api/schedule/{slot.Id}", Mapping.ToDto(slot));
        });

        schedule.MapDelete("/{id:guid}", async (Guid id, HttpContext http, ScheduleService service, CancellationToken cancellationToken) =>
        {
            await service.DeleteSlotAsync(http.Actor(), id, cancellationToken);
            return Results.NoContent();
        });
    }
}
