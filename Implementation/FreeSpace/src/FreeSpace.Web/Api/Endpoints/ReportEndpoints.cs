using FreeSpace.Application.Reports;
using FreeSpace.Web.Security;

namespace FreeSpace.Web.Api.Endpoints;

internal static class ReportEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder reports = api.MapGroup("/reports").AddEndpointFilter<SessionFilter>();

        reports.MapPost("/", async (GenerateReportRequest request, HttpContext http, ReportService service, CancellationToken cancellationToken) =>
        {
            var report = await service.GenerateUsageReportAsync(http.Actor(), request.From, request.To, cancellationToken);
            return Results.Created($"/api/reports/{report.Id}", Mapping.ToDto(report));
        });

        reports.MapGet("/", async (int? limit, HttpContext http, ReportService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListUsageReportsAsync(http.Actor(), limit ?? 20, cancellationToken)).Select(Mapping.ToSummary)));

        reports.MapGet("/{id:guid}", async (Guid id, HttpContext http, ReportService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.GetUsageReportAsync(http.Actor(), id, cancellationToken))));
    }
}
