using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.Host.Infrastructure;
using Flock.Host.Observability;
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
        services.AddHttpContextAccessor();
        services.AddScoped<ICorrelationContext, HttpCorrelationContext>();
        services.AddFlockMediator();
        services.AddScoped<IEventPublisher, InProcessEventPublisher>();
        services.AddSingleton<IDatabaseConfigurator>(DatabaseProvider.FromConfiguration(builder.Configuration));

        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
            ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
        services.AddExceptionHandler<GlobalExceptionHandler>();

        var mvc = services.AddControllers();
        foreach (var module in modules)
        {
            module.Register(services, builder.Configuration);
            mvc.PartManager.ApplicationParts.Add(new AssemblyPart(module.GetType().Assembly));
        }

        services.AddHealthChecks();
        return builder;
    }

    /// <summary>Builds the request pipeline. Exception handling comes first so it sees everything.</summary>
    public static WebApplication UseFlock(this WebApplication app, IReadOnlyList<IModule> modules)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseMiddleware<CorrelationIdMiddleware>();

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready");
        app.MapControllers();
        foreach (var module in modules)
        {
            module.MapEndpoints(app);
        }

        return app;
    }

    /// <summary>Applies each module's migrations, or creates its tables when the provider has none.</summary>
    public static async Task MigrateModulesAsync(this WebApplication app)
    {
        if (!app.Configuration.GetValue("Database:MigrateOnStartup", true))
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
