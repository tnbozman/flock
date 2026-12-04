using Flock.BuildingBlocks.Modules;
using Flock.Modules.Advisories;
using Flock.Modules.Agents;
using Flock.Modules.Assurance;
using Flock.Modules.Catalogue;
using Flock.Modules.Gateway;
using Flock.Modules.Identity;
using Flock.Modules.Insights;
using Flock.Modules.Intake;
using Flock.Modules.Notifications;
using Flock.Modules.Review;
using Flock.Providers.Maven;
using Flock.Providers.Npm;
using Flock.Providers.NuGet;
using Flock.Providers.Oci;
using Flock.Providers.PyPI;

namespace Flock.Host;

/// <summary>
/// The modules this host runs. This is the only place modules are listed, and the
/// host is the only project allowed to reference module projects.
/// </summary>
public static class ModuleCatalog
{
    public static readonly IReadOnlyList<IModule> All =
    [
        new IdentityModule(),
        new CatalogueModule(),
        new AdvisoriesModule(),
        new IntakeModule(),
        new ReviewModule(),
        new GatewayModule(),
        new NotificationsModule(),
        new InsightsModule(),
        new AssuranceModule(),
        new AgentsModule(),
    ];
}

/// <summary>
/// The package ecosystems the gate serves. Each provider is a package built on
/// <c>Flock.Providers.Sdk</c>; adding one here gives it a route at <c>/{ecosystem}/</c> (and, for registries, <c>/v2/{ecosystem}/</c>).
/// </summary>
public static class ProviderCatalog
{
    public static void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddNpmProvider(configuration);
        services.AddPyPIProvider(configuration);
        services.AddNuGetProvider(configuration);
        services.AddMavenProvider(configuration);
        services.AddOciProvider(configuration);
    }
}
