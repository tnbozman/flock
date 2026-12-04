using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Integration;
using Flock.Modules.Assurance.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Assurance;

/// <summary>
/// Proof the flock is cared for: groups (applications and portfolios) to report on, and governance evidence
/// sealed and signed each day for whichever GRC platform collects it. flock knows no GRC platform; it
/// publishes a versioned, documented evidence API, and a collector maps it.
/// </summary>
public sealed class AssuranceModule : IModule
{
    public string Name => AssuranceDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AssuranceOptions>().Bind(configuration.GetSection(AssuranceOptions.Section));
        services.AddModuleDbContext<AssuranceDbContext>(AssuranceDbContext.Schema);
        services.AddJobLeases<AssuranceDbContext>(AssuranceDbContext.Schema);
        services.AddScoped<IGroupRepository, GroupRepository>();
        services.AddScoped<IEvidenceRepository, EvidenceRepository>();
        services.AddScoped<IGroupService, GroupService>();
        services.AddScoped<IRiskProfileService, RiskProfileService>();
        services.AddScoped<IEvidenceService, EvidenceService>();
        services.AddSingleton<IEvidenceSigner, EvidenceSigner>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<IEvidenceReportService, EvidenceReportService>();
        services.AddHostedService<SealerWorker>();
        services.AddHostedService<ExposureWorker>();
        services.AddRequestHandler<GetGroupProjects, Result<IReadOnlyList<string>>, GetGroupProjectsHandler>();
        services.AddRequestHandler<FindGroupsOfProject, IReadOnlyList<GroupRef>, FindGroupsOfProjectHandler>();
        EvidenceRecorder.Register(services);
    }
}
