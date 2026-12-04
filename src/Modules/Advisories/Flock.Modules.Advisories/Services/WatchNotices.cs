using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Advisories.Integration;
using Flock.Modules.Catalogue.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Advisories.Services;

/// <summary>The kinds of notice the Advisories module raises once each (see <see cref="INoticeRepository"/>).</summary>
public static class NoticeKinds
{
    public const string FixAvailable = "fix-available";

    public const string AdvisoryFound = "advisory-found";

    public const string RiskExpiring = "risk-expiring";
}

/// <summary>
/// The good news and the reminders the watch gives, each once: a release that fixes a quarantined version, and a
/// risk acceptance about to run out. Thin events; agents and people read the details through the API or MCP.
/// </summary>
public interface IWatchNotices
{
    /// <summary>Looks for a release that fixes each quarantined version. Returns how many fixes it announced.</summary>
    Task<int> RaiseFixesAsync(CancellationToken cancellationToken);

    /// <summary>Finds risk acceptances that run out within <see cref="AdvisoriesOptions.ExpiryWarningDays"/>. Returns how many it announced.</summary>
    Task<int> RaiseExpiringAsync(CancellationToken cancellationToken);
}

internal sealed partial class WatchNotices(
    ISender sender,
    IFixPathService fixPaths,
    IAssessmentRepository assessments,
    INoticeRepository notices,
    IEventPublisher events,
    IOptions<AdvisoriesOptions> options,
    TimeProvider clock,
    ILogger<WatchNotices> logger) : IWatchNotices
{
    public async Task<int> RaiseFixesAsync(CancellationToken cancellationToken)
    {
        var raised = 0;
        foreach (var version in await sender.SendAsync(new ListQuarantinedPackages(), cancellationToken))
        {
            var purl = PackageUrl.Create(version.Ecosystem, version.Name, version.Version).ToString();
            var path = await fixPaths.GetAsync(purl, cancellationToken);
            if (!path.IsSuccess || path.Value!.Kind != FixKind.Upgrade || path.Value.Target is not { } target)
            {
                continue;
            }

            if (await notices.TryRecordAsync(NoticeKinds.FixAvailable, $"{purl} {target}", clock.GetUtcNow(), cancellationToken))
            {
                await events.PublishAsync(AdvisoryService.EventSource, new FixAvailable(purl, target, path.Value.Standing ?? FixStanding.NotRequested, [.. path.Value.Advisories.Select(a => a.Id)]), cancellationToken);
                raised++;
            }
        }

        if (raised > 0)
        {
            LogFixes(logger, raised);
        }

        return raised;
    }

    public async Task<int> RaiseExpiringAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var raised = 0;
        foreach (var assessment in await assessments.ListExpiringAsync(now, now.AddDays(options.Value.ExpiryWarningDays), cancellationToken))
        {
            if (await notices.TryRecordAsync(NoticeKinds.RiskExpiring, assessment.Id.ToString(), now, cancellationToken))
            {
                var purl = PackageUrl.Create(assessment.Ecosystem, assessment.Name, assessment.Version).ToString();
                await events.PublishAsync(AdvisoryService.EventSource, new RiskExpiring(assessment.Id, purl, assessment.Advisories, assessment.ExpiresAt, assessment.AssessorName), cancellationToken);
                raised++;
            }
        }

        if (raised > 0)
        {
            LogExpiring(logger, raised);
        }

        return raised;
    }

    [LoggerMessage(EventId = 7020, Level = LogLevel.Information, Message = "The watch found {Count} releases that fix quarantined versions")]
    private static partial void LogFixes(ILogger logger, int count);

    [LoggerMessage(EventId = 7021, Level = LogLevel.Information, Message = "{Count} risk acceptances run out soon; cyber leads were told")]
    private static partial void LogExpiring(ILogger logger, int count);
}

/// <summary>
/// Looks for risk acceptances about to run out every <see cref="AdvisoriesOptions.ExpiryCheckInterval"/> (daily), once
/// across all replicas: they share a lease on the job.
/// </summary>
internal sealed partial class RiskExpiryWorker(
    IServiceScopeFactory scopes,
    IOptions<AdvisoriesOptions> options,
    TimeProvider clock,
    ILogger<RiskExpiryWorker> logger) : BackgroundService
{
    public const string Job = "advisories.risk-expiry";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Watch)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
                await RunAsync(scopes, options.Value.ExpiryCheckInterval, stoppingToken);
                await Task.Delay(options.Value.ExpiryCheckInterval, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // One failed round must not stop the next.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
            }
        }
    }

    /// <summary>One round, if this replica holds the job. False when another one does.</summary>
    internal static async Task<bool> RunAsync(IServiceScopeFactory scopes, TimeSpan interval, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var lease = scope.ServiceProvider.GetRequiredKeyedService<IJobLease>(AdvisoriesDbContext.Schema);
        if (!await lease.TryClaimAsync(Job, interval, cancellationToken))
        {
            return false;
        }

        await scope.ServiceProvider.GetRequiredService<IWatchNotices>().RaiseExpiringAsync(cancellationToken);
        return true;
    }

    [LoggerMessage(EventId = 7022, Level = LogLevel.Error, Message = "Looking for risk acceptances about to run out failed; it will try again next round")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
