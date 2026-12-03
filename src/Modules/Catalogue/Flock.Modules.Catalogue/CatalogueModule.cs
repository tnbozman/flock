using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Catalogue.Integration;
using Flock.Modules.Catalogue.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Catalogue;

/// <summary>The record of the flock: every package version and where it stands.</summary>
public sealed class CatalogueModule : IModule
{
    public string Name => CatalogueDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<CatalogueDbContext>(CatalogueDbContext.Schema);
        services.AddScoped<IPackageVersionRepository, PackageVersionRepository>();
        services.AddScoped<IPackageStatusService, PackageStatusService>();
        services.AddScoped<IDecisionService, DecisionService>();
        services.AddScoped<IPackagesService, PackagesService>();
        services.AddRequestHandler<GetVersionStates, IReadOnlyList<VersionState>, GetVersionStatesHandler>();
        services.AddRequestHandler<RecordDecision, Result<int>, RecordDecisionHandler>();
        services.AddRequestHandler<GetPackageStatus, PackageStatus, GetPackageStatusHandler>();
        services.AddRequestHandler<GetApprovedVersions, IReadOnlyList<ApprovedVersion>, GetApprovedVersionsHandler>();
    }
}
