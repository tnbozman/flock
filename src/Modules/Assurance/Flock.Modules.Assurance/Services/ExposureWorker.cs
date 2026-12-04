using Flock.BuildingBlocks.Data;
using Flock.Modules.Assurance.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Assurance.Services;

/// <summary>
/// Every hour: works out each application's exposure against today's advisories and announces what changed, so a
/// fix that passes its window is noticed without anyone asking. One replica at a time, under a lease.
/// </summary>
internal sealed partial class ExposureWorker(IServiceScopeFactory scopes, IOptions<AssuranceOptions> options, TimeProvider clock, ILogger<ExposureWorker> logger) : BackgroundService
{
    /// <summary>The worker's lease.</summary>
    public const string Job = "assurance.exposure";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.Products.EvaluateInterval;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken); // let the watch and the sealer go first
                await RunOnceAsync(scopes, interval, stoppingToken);
                await Task.Delay(interval, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed round must not stop the worker.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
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

        await services.GetRequiredService<IProductService>().EvaluateAllAsync(cancellationToken);
        return true;
    }

    [LoggerMessage(EventId = 12043, Level = LogLevel.Error, Message = "A round of application exposure checks failed; trying again next round")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
