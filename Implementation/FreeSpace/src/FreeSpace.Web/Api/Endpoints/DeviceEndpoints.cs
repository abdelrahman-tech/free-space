using FreeSpace.Application.Devices;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Web.Security;

namespace FreeSpace.Web.Api.Endpoints;

internal static class DeviceEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder devices = api.MapGroup("/devices").AddEndpointFilter<SessionFilter>();

        devices.MapGet("/mine", async (HttpContext http, DeviceService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListMyDevicesAsync(http.Actor(), cancellationToken)).Select(Mapping.ToDto)));

        devices.MapGet("/", async (string? status, Guid? instructorId, HttpContext http, DeviceService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListDevicesAsync(http.Actor(), QueryEnum<DeviceStatus>(status, nameof(status)), instructorId, cancellationToken)).Select(Mapping.ToDto)));

        devices.MapPost("/", async (EnrollDeviceRequest request, HttpContext http, DeviceService service, CancellationToken cancellationToken) =>
        {
            Device device = await service.EnrollDeviceAsync(http.Actor(), request.PublicKey ?? string.Empty, request.Label, attestationEvidence: null, cancellationToken);
            return Results.Created($"/api/devices/{device.Id}", Mapping.ToDto(device));
        });

        devices.MapPost("/{id:guid}/approve", async (Guid id, HttpContext http, DeviceService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.ApproveDeviceAsync(http.Actor(), id, cancellationToken))));

        devices.MapPost("/{id:guid}/revoke", async (Guid id, HttpContext http, DeviceService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.RevokeDeviceAsync(http.Actor(), id, cancellationToken))));

        devices.MapPost("/{id:guid}/challenge", async (Guid id, HttpContext http, DeviceService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.IssueChallengeAsync(http.Actor(), id, cancellationToken))));
    }

    /// <summary>Parses an optional enum query value by name only (no numbers), so "?status=7" is a 400, not a silent filter on nothing.</summary>
    internal static TEnum? QueryEnum<TEnum>(string? text, string parameterName) where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (char.IsDigit(text[0]) || !Enum.TryParse(text.Trim(), ignoreCase: true, out TEnum value) || !Enum.IsDefined(value))
            throw new DomainValidationException(parameterName, $"{parameterName} must be one of: {string.Join(", ", Enum.GetNames<TEnum>().Select(name => char.ToLowerInvariant(name[0]) + name[1..]))}.");
        return value;
    }
}
