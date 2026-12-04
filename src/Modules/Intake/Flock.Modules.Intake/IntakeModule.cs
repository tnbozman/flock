using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Intake.Data;
using Flock.Modules.Intake.Integration;
using Flock.Modules.Intake.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Intake;

/// <summary>
/// Checking new arrivals: a developer uploads a lockfile, and Intake reads its whole tree, diffs
/// it against the flock and checks every new version's hash upstream before a reviewer sees it.
/// </summary>
public sealed class IntakeModule : IModule
{
    public string Name => IntakeDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IntakeOptions>().Bind(configuration.GetSection(IntakeOptions.Section));
        services.AddModuleDbContext<IntakeDbContext>(IntakeDbContext.Schema);
        services.AddScoped<IRequestRepository, RequestRepository>();
        services.AddScoped<IRequestService, RequestService>();
        services.AddRequestHandler<GetRequest, RequestDetail?, GetRequestHandler>();
        services.AddRequestHandler<ListRequests, IReadOnlyList<RequestSummary>, ListRequestsHandler>();
        services.AddRequestHandler<FindPendingRequest, Guid?, FindPendingRequestHandler>();
        services.AddRequestHandler<FindRequesters, IReadOnlyList<Requester>, FindRequestersHandler>();
        services.AddRequestHandler<FindUsage, IReadOnlyList<PackageUsage>, FindUsageHandler>();
        services.AddRequestHandler<ListProjectPackages, IReadOnlyList<ProjectPackage>, ListProjectPackagesHandler>();
        services.AddRequestHandler<CloseRequest, Result<RequestDetail>, CloseRequestHandler>();
        services.AddRequestHandler<ReopenRequest, bool, ReopenRequestHandler>();
        services.AddRequestHandler<SubmitPackageRequest, Result<RequestDetail>, SubmitPackageRequestHandler>();
        services.AddScoped<IIntegrationEventHandler<RiskAccepted>, ReassessOnRiskAccepted>();
    }
}
