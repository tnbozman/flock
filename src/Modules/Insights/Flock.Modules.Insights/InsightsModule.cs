using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Modules;
using Flock.Modules.Insights.Data;
using Flock.Modules.Insights.Integration;
using Flock.Modules.Insights.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Insights;

/// <summary>
/// The health of the herd: a dashboard, proposed rules replayed against history, and the audit trail.
/// Built only from the integration events every other module raises; it reads no other module's data.
/// </summary>
public sealed class InsightsModule : IModule
{
    public string Name => InsightsDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<InsightsDbContext>(InsightsDbContext.Schema);
        services.AddScoped<IInsightsRepository, InsightsRepository>();
        services.AddSingleton<InsightsMetrics>();
        services.AddScoped<IInsightsService, InsightsService>();
        InsightsRecorder.Register(services);
    }
}
