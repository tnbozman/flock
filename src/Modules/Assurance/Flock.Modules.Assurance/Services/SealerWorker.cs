using Flock.BuildingBlocks.Data;
using Flock.Modules.Assurance.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Assurance.Services;

/// <summary>
/// Every few minutes: notes the review policy in force, seals each finished UTC day, and removes evidence past
/// its retention. One replica does it at a time, under a lease in the assurance schema, so the app tier stays
/// stateless and a day is sealed once however many replicas run.
/// </summary>
internal sealed partial class SealerWorker(IServiceScopeFactory scopes, IOptions<AssuranceOptions> options, TimeProvider clock, ILogger<SealerWorker> logger) : BackgroundService
{
    /// <summary>The sealer's lease.</summary>
    public const string Job = "assurance.sealer";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.SealerInterval;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(scopes, interval, stoppingToken);
                await Task.Delay(interval, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed round must not stop the sealer.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
                await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            }
        }
    }

    /// <summary>One round, if this replica holds the lease. True when it did.</summary>
    public static async Task<bool> RunOnceAsync(IServiceScopeFactory scopes, TimeSpan interval, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        if (!await services.GetRequiredKeyedService<IJobLease>(AssuranceDbContext.Schema).TryClaimAsync(Job, interval * 3, cancellationToken))
        {
            return false;
        }

        await services.GetRequiredService<IRiskProfileService>().ObserveAsync(cancellationToken);
        var evidence = services.GetRequiredService<IEvidenceService>();
        await evidence.SealDueAsync(cancellationToken);
        await evidence.PurgeAsync(cancellationToken);
        return true;
    }

    [LoggerMessage(EventId = 12032, Level = LogLevel.Error, Message = "A round of evidence sealing failed; trying again shortly")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
