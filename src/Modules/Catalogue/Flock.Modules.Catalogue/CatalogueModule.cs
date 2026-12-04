using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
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
        services.AddJobLeases<CatalogueDbContext>(CatalogueDbContext.Schema);
        services.AddRequestHandler<ClaimJob, bool, ClaimJobHandler>();
        services.AddScoped<IJobResultRepository, JobResultRepository>();
        services.AddRequestHandler<SaveJobResult, bool, SaveJobResultHandler>();
        services.AddRequestHandler<GetJobResult, string?, GetJobResultHandler>();
        services.AddScoped<IPackageStatusService, PackageStatusService>();
        services.AddScoped<IDecisionService, DecisionService>();
        services.AddScoped<IPackagesService, PackagesService>();
        services.AddScoped<IQuarantineService, QuarantineService>();
        services.AddRequestHandler<GetPackageStatus, PackageStatus, GetPackageStatusHandler>();
        services.AddRequestHandler<GetApprovedVersions, IReadOnlyList<ApprovedVersion>, GetApprovedVersionsHandler>();
        services.AddRequestHandler<GetVersionStates, IReadOnlyList<VersionState>, GetVersionStatesHandler>();
        services.AddRequestHandler<RecordDecision, Result<int>, RecordDecisionHandler>();
        services.AddRequestHandler<ListApprovedPackages, IReadOnlyList<PackageKey>, ListApprovedPackagesHandler>();
        services.AddRequestHandler<ListQuarantinedPackages, IReadOnlyList<PackageKey>, ListQuarantinedPackagesHandler>();
        services.AddRequestHandler<QuarantineVersions, int, QuarantineVersionsHandler>();
        services.AddRequestHandler<AcceptRisk, Result<PackageState>, AcceptRiskHandler>();
        services.AddRequestHandler<RecordDeprecations, int, RecordDeprecationsHandler>();
        services.AddScoped<IIntegrationEventHandler<Flock.Modules.Gateway.Contracts.UpstreamMissing>, MarkLostOnUpstreamMissing>();
        AddMirror(services, configuration);
    }

    /// <summary>The read-only allowlist mirror, when one is configured. See docs/allowlist-mirror.md.</summary>
    private static void AddMirror(IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(MirrorOptions.Section).Get<MirrorOptions>() ?? new MirrorOptions();
        services.AddOptions<MirrorOptions>().Bind(configuration.GetSection(MirrorOptions.Section));
        switch (options.Kind?.ToLowerInvariant())
        {
            case null or "" or "none":
                return;
            case "github":
                if (string.IsNullOrWhiteSpace(options.Repository) || string.IsNullOrWhiteSpace(options.Token))
                {
                    throw new InvalidOperationException("Catalogue:Mirror with Kind github needs Repository (owner/name) and Token.");
                }

                services.AddHttpClient<IMirrorTarget, GitHubMirrorTarget>(GitHubMirrorTarget.HttpClientName, GitHubMirrorTarget.Configure);
                break;
            case "directory":
                if (string.IsNullOrWhiteSpace(options.Path))
                {
                    throw new InvalidOperationException("Catalogue:Mirror with Kind directory needs Path.");
                }

                services.AddSingleton<IMirrorTarget, DirectoryMirrorTarget>();
                break;
            default:
                throw new InvalidOperationException($"Catalogue:Mirror:Kind '{options.Kind}' isn't supported. Use github or directory.");
        }

        services.AddSingleton<MirrorQueue>();
        services.AddScoped<IIntegrationEventHandler<PackageVersionsChanged>, MirrorOnChange>();
        services.AddHostedService<AllowlistMirrorWorker>();
    }
}
