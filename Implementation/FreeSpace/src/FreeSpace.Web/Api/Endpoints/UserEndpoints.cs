using FreeSpace.Application.Users;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;
using FreeSpace.Web.Security;

namespace FreeSpace.Web.Api.Endpoints;

internal static class UserEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder users = api.MapGroup("/users").AddEndpointFilter<SessionFilter>();

        users.MapGet("/", async (string? type, HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListUsersAsync(http.Actor(), DeviceEndpoints.QueryEnum<UserType>(type, nameof(type)), cancellationToken)).Select(Mapping.ToDto)));

        users.MapPost("/", async (CreateUserRequest request, HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
        {
            User user = await service.CreateUserAsync(http.Actor(), new UserData(request.UserType, request.Username!, request.FullName!, request.Email,
                request.Password ?? string.Empty, request.EmployeeId, request.Title, request.Department, request.Office, request.PermissionCodes), cancellationToken);
            return Results.Created($"/api/users/{user.Id}", Mapping.ToDto(user));
        });

        users.MapGet("/{id:guid}", async (Guid id, HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.GetUserAsync(http.Actor(), id, cancellationToken))));

        users.MapPut("/{id:guid}", async (Guid id, UpdateUserRequest request, HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.UpdateUserAsync(http.Actor(), id, new UserProfileData(request.FullName!, request.Email), cancellationToken))));

        users.MapPut("/{id:guid}/permissions", async (Guid id, SetPermissionsRequest request, HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.SetPermissionsAsync(http.Actor(), id,
                request.PermissionCodes ?? throw new DomainValidationException("permissionCodes", "permissionCodes is required."), cancellationToken))));

        users.MapDelete("/{id:guid}", async (Guid id, HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
        {
            await service.DeleteUserAsync(http.Actor(), id, cancellationToken);
            return Results.NoContent();
        });

        users.MapPost("/{id:guid}/activate", async (Guid id, HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
            Results.Ok(Mapping.ToDto(await service.ActivateUserAsync(http.Actor(), id, cancellationToken))));

        users.MapPost("/{id:guid}/reset-password", async (Guid id, ResetPasswordRequest request, HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
        {
            await service.ResetPasswordAsync(http.Actor(), id, request.NewPassword ?? string.Empty, cancellationToken);
            return Results.NoContent();
        });

        api.MapGet("/permissions", async (HttpContext http, UserManagementService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListPermissionsAsync(http.Actor(), cancellationToken)).Select(permission => new PermissionDto(permission.Code, permission.Description))))
            .AddEndpointFilter<SessionFilter>();
    }
}
