using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Auth;
using FreeSpace.Application.Devices;
using FreeSpace.Application.Occupancy;
using FreeSpace.Application.Realtime;
using FreeSpace.Application.Reports;
using FreeSpace.Application.Rooms;
using FreeSpace.Application.Security;
using FreeSpace.Application.Users;
using FreeSpace.Domain.Common;
using FreeSpace.Infrastructure.Persistence;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Time;
using FreeSpace.Web.Api;
using FreeSpace.Web.Api.Endpoints;
using FreeSpace.Web.Configuration;
using FreeSpace.Web.Hosting;
using FreeSpace.Web.Security;
using FreeSpace.Web.Setup;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;

namespace FreeSpace.Web;

/// <summary>Composition root. <see cref="CreateAsync"/> is what both <c>Program</c> and the integration tests call.</summary>
public static class FreeSpaceApplication
{
    public static async Task<WebApplication> CreateAsync(string[] args, Action<WebApplicationBuilder>? configure = null,
        TimeProvider? clock = null, CancellationToken cancellationToken = default)
    {
        string webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = Directory.Exists(webRoot) ? webRoot : null,
        });
        // The file written by `setup` sits below environment variables and the command line, and below whatever the caller configures.
        LocalConfigFile.AddTo(builder.Configuration, LocalConfigFile.ResolvePath(builder.Configuration[LocalConfigFile.PathSettingName], Directory.GetCurrentDirectory()));
        LocalConfigFile.ReapplyHigherPrioritySources(builder.Configuration, args);
        configure?.Invoke(builder);
        FreeSpace.Web.Lan.LanMode.Apply(builder, clock ?? TimeProvider.System);

        FreeSpaceSettings settings = builder.Configuration.GetSection(FreeSpaceSettings.SectionName).Get<FreeSpaceSettings>() ?? new FreeSpaceSettings();
        byte[] signingKey = settings.Validate(builder.Environment.IsDevelopment());
        FreeSpaceSettings.ValidateAllowedHosts(builder.Configuration["AllowedHosts"], builder.Environment.IsDevelopment());

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 64 * 1024;           // the largest legitimate body is a few hundred bytes
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
        });
        builder.Services.AddFreeSpace(settings, signingKey, new MicrosecondPrecisionTimeProvider(clock ?? TimeProvider.System));

        WebApplication app = builder.Build();
        app.UseFreeSpacePipeline(settings);
        try
        {
            await StartupInitializer.InitializeAsync(app.Services, cancellationToken);
        }
        catch (Exception error) when (error is not DomainValidationException && StartupDiagnostics.Describe(error, settings.ConnectionString) is { } explanation)
        {
            throw new StartupFailedException(explanation, error);
        }
        return app;
    }

    internal static IServiceCollection AddFreeSpace(this IServiceCollection services, FreeSpaceSettings settings, byte[] signingKey, TimeProvider clock)
    {
        services.AddSingleton(settings);
        services.AddSingleton(clock);
        services.ConfigureHttpJsonOptions(options => ApiJson.Configure(options.SerializerOptions));
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);   // let ApiExceptionMiddleware write one problem+json for binding failures too
        services.AddFreeSpaceRateLimiting(settings);

        services.AddSingleton(_ => PgDataSource.FromConnectionString(settings.ConnectionString!));
        services.AddSingleton<IUserRepository, PostgresUserRepository>();
        services.AddSingleton<IPermissionRepository, PostgresPermissionRepository>();
        services.AddSingleton<IDeviceRepository, PostgresDeviceRepository>();
        services.AddSingleton<IScanChallengeRepository, PostgresScanChallengeRepository>();
        services.AddSingleton<IRoomRepository, PostgresRoomRepository>();
        services.AddSingleton<IOccupancyRepository, PostgresOccupancyRepository>();
        services.AddSingleton<IScheduleSlotRepository, PostgresScheduleSlotRepository>();
        services.AddSingleton<IUsageReportRepository, PostgresUsageReportRepository>();
        services.AddSingleton<IRoomStatusQuery, PostgresRoomStatusQuery>();

        services.AddSingleton<IRoomStatusPublisher, RoomStatusPublisher>();
        services.AddSingleton<ISessionTokenService>(_ => new HmacSessionTokenService(signingKey));
        services.AddSingleton<ITokenRevocationStore, InMemoryTokenRevocationStore>();
        services.AddSingleton<ILoginThrottle, InMemoryLoginThrottle>();   // per client address + username
        services.AddSingleton<IAttestationVerifier, NoAttestationVerifier>();

        services.AddSingleton(new AuthOptions(TimeSpan.FromHours(settings.SessionHours), settings.PasswordIterations));
        services.AddSingleton(new RoomOptions(settings.PublicBaseUrl!));
        services.AddSingleton(new ReportOptions(settings.TimeZoneId));
        services.AddSingleton(new AutoCheckoutOptions(settings.AutoCheckoutIntervalSeconds));
        // Built by hand on purpose: letting the container pick the constructor would hand the per-client throttle in as the
        // account-wide one too, and every failure would be counted twice.
        services.AddSingleton(provider => new AuthService(
            provider.GetRequiredService<IUserRepository>(), provider.GetRequiredService<ISessionTokenService>(),
            provider.GetRequiredService<ITokenRevocationStore>(), provider.GetRequiredService<ILoginThrottle>(), clock,
            provider.GetRequiredService<AuthOptions>(),
            new InMemoryLoginThrottle(clock, new LoginThrottleOptions(settings.AccountLockoutFailures, FailureWindow: TimeSpan.FromMinutes(15), LockDuration: TimeSpan.FromMinutes(5)))));
        services.AddSingleton<DeviceService>();
        services.AddSingleton<OccupancyService>();
        services.AddSingleton<AutoCheckoutScheduler>();
        services.AddSingleton<RoomService>();
        services.AddSingleton<ScheduleService>();
        services.AddSingleton<ReportService>();
        services.AddSingleton<UserManagementService>();

        services.AddSingleton<SessionCookie>();
        services.AddSingleton<AuditLog>();
        services.AddSingleton(new LiveStreamLimiter(settings.MaximumLiveStreams));
        services.AddSingleton(new LiveStreamTiming(TimeSpan.FromSeconds(settings.LiveStreamRecheckSeconds)));
        services.AddSingleton<MaintenanceWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<MaintenanceWorker>());
        return services;
    }

    internal static void UseFreeSpacePipeline(this WebApplication app, FreeSpaceSettings settings)
    {
        if (settings.TrustForwardedHeaders)
        {
            ForwardedHeadersOptions forwarded = new() { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 1 };
            forwarded.KnownIPNetworks.Clear();   // the operator vouches for the proxy by enabling TrustForwardedHeaders
            forwarded.KnownProxies.Clear();
            app.UseForwardedHeaders(forwarded);
        }

        app.UseMiddleware<SecurityHeadersMiddleware>();
        // Routing answers unknown paths (404), wrong methods (405) and unsupported content types (415) with an empty body;
        // give API clients the same problem+json shape they get for every other failure. Pages and files keep the browser default.
        app.UseStatusCodePages(async context =>
        {
            HttpContext http = context.HttpContext;
            if (!http.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)) return;
            int status = http.Response.StatusCode;
            string detail = status switch
            {
                StatusCodes.Status404NotFound => "There is no such API endpoint.",
                StatusCodes.Status405MethodNotAllowed => "That HTTP method is not supported here.",
                StatusCodes.Status415UnsupportedMediaType => "Send the body as application/json.",
                _ => "The request could not be completed.",
            };
            await Results.Problem(statusCode: status, title: Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status), detail: detail,
                extensions: new Dictionary<string, object?> { ["traceId"] = http.TraceIdentifier }).ExecuteAsync(http);
        });
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                bool isHtml = context.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
                context.Context.Response.Headers.CacheControl = isHtml ? "no-cache" : "public, max-age=3600";
            },
        });

        app.UseRouting();
        app.UseMiddleware<AuditMiddleware>();   // outside the exception middleware, so it sees the final status of every API response
        app.UseMiddleware<ApiExceptionMiddleware>();
        app.UseRateLimiter();
        app.UseMiddleware<CsrfGuardMiddleware>();

        RouteGroupBuilder api = app.MapGroup("/api");
        api.MapGet("/health", async (PgDataSource dataSource, CancellationToken cancellationToken) =>
        {
            await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken);
            await session.QueryAsync("SELECT 1", null, cancellationToken);
            return Results.Ok(new HealthDto("ok", "ok"));
        });
        AuthEndpoints.Map(api);
        RoomEndpoints.Map(api);
        ScheduleEndpoints.Map(api);
        DeviceEndpoints.Map(api);
        OccupancyEndpoints.Map(api);
        UserEndpoints.Map(api);
        ReportEndpoints.Map(api);
        StreamEndpoints.Map(api);
    }
}
