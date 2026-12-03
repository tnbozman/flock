using System.Text.Json.Serialization;
using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.Host.Infrastructure;
using Flock.Host.Observability;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.EntityFrameworkCore;

namespace Flock.Host;

public static class HostingExtensions
{
    /// <summary>Registers cross-cutting services, then every module, through its <see cref="IModule"/>.</summary>
    public static WebApplicationBuilder AddFlock(this WebApplicationBuilder builder, IReadOnlyList<IModule> modules)
    {
        var services = builder.Services;

        builder.AddFlockObservability();

        services.AddSingleton(TimeProvider.System);

        // Stateless: any number of replicas can serve one database. Each gets its own id for job leases.
        services.AddSingleton(Replica.New());
        services.Configure<HostOptions>(o => o.ShutdownTimeout = builder.Configuration.GetValue("Host:ShutdownTimeout", TimeSpan.FromSeconds(25)));
        services.AddHttpContextAccessor();
        services.AddScoped<ICorrelationContext, HttpCorrelationContext>();
        services.AddFlockMediator();
        services.AddSingleton<IDatabaseConfigurator>(DatabaseProvider.FromConfiguration(builder.Configuration));

        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
            ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
        services.AddExceptionHandler<GlobalExceptionHandler>();

        ProviderCatalog.Register(services, builder.Configuration);

        var mvc = services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        foreach (var module in modules)
        {
            module.Register(services, builder.Configuration);
            mvc.PartManager.ApplicationParts.Add(new AssemblyPart(module.GetType().Assembly));
        }

        // Every event goes through the outbox, so a delivery outlives the replica that raised it.
        // After the modules: the outbox learns the event types from the handlers they registered.
        services.AddEventOutbox(builder.Configuration);

        // Deny by default: every endpoint needs a signed-in person unless it opts out.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddHealthChecks()
            .AddCheck<ShutdownReadiness>("shutdown", tags: ["ready"])
            .AddCheck<DatabaseReadiness>("database", tags: ["ready"]);
        return builder;
    }

    /// <summary>Builds the request pipeline. Exception handling comes first so it sees everything.</summary>
    public static WebApplication UseFlock(this WebApplication app, IReadOnlyList<IModule> modules)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseFlockWebApp();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();
        app.MapControllers();
        app.MapFlockWebAppFallback();
        foreach (var module in modules)
        {
            module.MapEndpoints(app);
        }

        return app;
    }

    /// <summary>
    /// Applies each module's migrations (and the event outbox's), or creates its tables when the provider has none.
    /// <paramref name="force"/> migrates even when <c>Database:MigrateOnStartup</c> is false.
    /// </summary>
    public static async Task MigrateModulesAsync(this WebApplication app, bool force = false)
    {
        if (!force && !app.Configuration.GetValue("Database:MigrateOnStartup", true))
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        foreach (var context in scope.ServiceProvider.GetServices<DbContextOptions>()
                     .Select(o => (DbContext)scope.ServiceProvider.GetRequiredService(o.ContextType)))
        {
            await DatabaseProvider.ApplySchemaAsync(context);
        }
    }
}
