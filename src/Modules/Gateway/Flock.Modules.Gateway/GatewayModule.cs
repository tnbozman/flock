using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Gateway.Controllers;
using Flock.Modules.Gateway.Integration;
using Flock.Modules.Gateway.Services;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Gateway;

/// <summary>
/// The gate: the only way in or out of the field. Package managers talk to it; it serves only
/// approved versions, streams them from upstream without keeping a copy, and verifies every
/// download against the hash recorded at approval. Ecosystems plug in as providers.
/// </summary>
public sealed class GatewayModule : IModule
{
    public string Name => "gateway";

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<GatewayOptions>().Bind(configuration.GetSection(GatewayOptions.Section));
        services.Configure<RouteOptions>(o =>
        {
            o.SetParameterPolicy<EcosystemRouteConstraint>(EcosystemRouteConstraint.Name);
            o.SetParameterPolicy<RegistryRouteConstraint>(RegistryRouteConstraint.Name);
        });
        services.AddSingleton<GatewayMetrics>();
        services.AddScoped<IGatewayService, GatewayService>();
        services.AddOptions<HeadCountOptions>().Bind(configuration.GetSection(HeadCountOptions.Section));
        services.AddScoped<IHeadCountService, HeadCountService>();
        services.AddHostedService<HeadCountWorker>();
        services.AddRequestHandler<ReadLockfile, Result<LockfileTree>, ReadLockfileHandler>();
        services.AddRequestHandler<GetUpstreamIntegrities, Result<IReadOnlyDictionary<string, string?>>, GetUpstreamIntegritiesHandler>();
        services.AddRequestHandler<DescribeUpstreamVersions, Result<IReadOnlyDictionary<string, UpstreamVersion?>>, DescribeUpstreamVersionsHandler>();
        services.AddOptions<CompareOptions>().Bind(configuration.GetSection(CompareOptions.Section));
        services.AddSingleton<ComparisonSlots>();
        services.AddScoped<IComparisonService, ComparisonService>();
        services.AddRequestHandler<CompareVersions, Result<VersionComparison>, CompareVersionsHandler>();
        services.AddRequestHandler<GetEcosystems, IReadOnlyList<string>, GetEcosystemsHandler>();
    }
}
