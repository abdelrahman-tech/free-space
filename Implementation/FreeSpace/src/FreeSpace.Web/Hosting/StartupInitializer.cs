using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Application.Users;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Persistence;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Web.Configuration;

namespace FreeSpace.Web.Hosting;

/// <summary>Runs before the first request: applies pending migrations and, on an empty system, creates the first administrator.</summary>
public static class StartupInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("FreeSpace.Startup");
        FreeSpaceSettings settings = services.GetRequiredService<FreeSpaceSettings>();

        MigrationReport report = await new Migrator(services.GetRequiredService<PgDataSource>()).MigrateAsync(cancellationToken);
        logger.LogInformation("Database ready: {Applied} migration(s) applied now, {Existing} already present.", report.AppliedNow.Count, report.AlreadyApplied);

        if (settings.Bootstrap.AdminUsername is not { Length: > 0 } username) return;
        IUserRepository users = services.GetRequiredService<IUserRepository>();
        if ((await users.ListAsync(null, cancellationToken)).Count > 0) return; // only ever seeds an empty system

        UserManagementService management = services.GetRequiredService<UserManagementService>();
        Actor installer = new(Guid.CreateVersion7(), UserType.Admin, PermissionCodes.All.ToHashSet(StringComparer.Ordinal));
        await management.CreateUserAsync(installer, new UserData(UserType.Admin, username, settings.Bootstrap.AdminFullName, null,
            settings.Bootstrap.AdminPassword!, Office: "Installation"), cancellationToken);
        logger.LogWarning("Created the first administrator '{Username}'. Sign in and change the password, then remove FreeSpace:Bootstrap from the configuration.", username);
    }
}
