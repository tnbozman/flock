using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Catalogue.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Gateway.Services;

/// <summary>
/// Runs the head count every night at <see cref="HeadCountOptions.At"/> (UTC). Every replica wakes,
/// and the one that claims the night's lease counts; the others go back to sleep.
/// </summary>
internal sealed partial class HeadCountWorker(
    IServiceScopeFactory scopes,
    IOptions<HeadCountOptions> options,
    TimeProvider clock,
    ILogger<HeadCountWorker> logger) : BackgroundService
{
    /// <summary>The head count's lease, kept for it by the Catalogue.</summary>
    public const string Job = HeadCountService.Job;

    // Shorter than a day, so tomorrow night any replica can claim it again.
    private static readonly TimeSpan Lease = TimeSpan.FromHours(20);

    /// <summary>How long from <paramref name="now"/> until the next run at <paramref name="at"/> past midnight UTC.</summary>
    internal static TimeSpan UntilNext(DateTimeOffset now, TimeSpan at)
    {
        var utc = now.ToUniversalTime();
        var next = new DateTimeOffset(utc.Date, TimeSpan.Zero) + at;
        if (next <= utc)
        {
            next = next.AddDays(1);
        }

        return next - utc;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(UntilNext(clock.GetUtcNow(), options.Value.At), clock, stoppingToken);
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<ISender>().SendAsync(new ClaimJob(Job, Lease), stoppingToken))
                {
                    await scope.ServiceProvider.GetRequiredService<IHeadCountService>().CountAsync(HeadCountService.Nightly, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // One failed night must not stop the next.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(EventId = 3013, Level = LogLevel.Error, Message = "The nightly head count failed; it will run again tomorrow")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
