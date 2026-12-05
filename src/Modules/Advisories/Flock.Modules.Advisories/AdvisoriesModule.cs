using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Advisories.Integration;
using Flock.Modules.Advisories.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Advisories;

/// <summary>
/// The sick pen: which published advisories (OSV, with CISA KEV and FIRST EPSS) affect package
/// versions, instant quarantine of approved versions with severe ones, and cyber leads' risk
/// assessments that let a version in for a while. Feeds that can't answer fail closed.
/// </summary>
public sealed class AdvisoriesModule : IModule
{
    public string Name => AdvisoriesDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AdvisoriesOptions>().Bind(configuration.GetSection(AdvisoriesOptions.Section));
        AddFeed(services, OsvDatabase.HttpClientName, o => o.Osv);
        AddFeed(services, KnownExploitedCatalog.HttpClientName, o => o.KnownExploited);
        AddFeed(services, EpssScores.HttpClientName, o => o.Epss);
        services.AddHttpClient(TrivyScanner.HttpClientName, (sp, client) => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<OsvDatabase>();
        services.AddSingleton<ITrivyRunner, TrivyProcessRunner>();
        services.AddSingleton<TrivyScanner>();
        services.AddSingleton<IVulnerabilityDatabase, VulnerabilitySources>();
        services.AddSingleton<IKnownExploitedCatalog, KnownExploitedCatalog>();
        services.AddSingleton<IExploitPrediction, EpssScores>();

        services.AddModuleDbContext<AdvisoriesDbContext>(AdvisoriesDbContext.Schema);
        services.AddScoped<IAssessmentRepository, AssessmentRepository>();
        services.AddScoped<IWatchStateRepository, WatchStateRepository>();
        services.AddScoped<INoticeRepository, NoticeRepository>();
        services.AddScoped<IWatchNotices, WatchNotices>();
        services.AddHostedService<RiskExpiryWorker>();
        services.AddJobLeases<AdvisoriesDbContext>(AdvisoriesDbContext.Schema);
        services.AddScoped<IAdvisoryService, AdvisoryService>();
        services.AddScoped<IAssessmentService, AssessmentService>();
        services.AddScoped<IFixPathService, FixPathService>();
        services.AddRequestHandler<GetFixPath, Result<FixPath>, GetFixPathHandler>();
        services.AddSingleton<IFlockWatch, FlockWatch>();
        services.AddHostedService<FlockWatchWorker>();
        services.AddRequestHandler<FindAdvisories, Result<IReadOnlyList<VersionAdvisories>>, FindAdvisoriesHandler>();
        services.AddRequestHandler<GetAssessmentRules, AssessmentRules, AssessmentHandlers>();
        services.AddRequestHandler<ListAssessments, IReadOnlyList<AssessmentSummary>, AssessmentHandlers>();
    }

    private static void AddFeed(IServiceCollection services, string name, Func<AdvisoriesOptions, Uri> address) =>
        services.AddHttpClient(name, (sp, client) =>
        {
            var uri = address(sp.GetRequiredService<IOptions<AdvisoriesOptions>>().Value);
            client.BaseAddress = uri.AbsoluteUri.EndsWith('/') || uri.AbsolutePath.Contains('.', StringComparison.Ordinal) ? uri : new Uri(uri.AbsoluteUri + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("flock/1.0 (+https://github.com/tnbozman/flock)");
        });
}
