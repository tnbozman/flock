using System.Text.Json;
using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Advisories.Integration;
using Flock.Modules.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Advisories.Services;

/// <summary>How the watch is doing, for the web app.</summary>
/// <param name="Enabled">Whether the watch runs on its own.</param>
/// <param name="Interval">How often it runs.</param>
/// <param name="LastRunAt">When it last ran, if it has since flock started.</param>
/// <param name="LastResult">What its last successful scan found.</param>
/// <param name="FailingSince">When it started failing, while a feed can't answer.</param>
/// <param name="Failure">Why it's failing.</param>
public sealed record WatchStatus(bool Enabled, TimeSpan Interval, DateTimeOffset? LastRunAt, ScanResult? LastResult, DateTimeOffset? FailingSince, string? Failure);

/// <summary>
/// The watch: scans every version in the flock against the advisory feeds on its own, every hour,
/// so a new malware report, KEV listing or critical advisory quarantines a version within the hour.
/// However many replicas run, one scans each round: they share a lease on the job, and the watch's
/// state lives in the database, so every replica reports the same status.
/// </summary>
public interface IFlockWatch
{
    Task<WatchStatus> GetStatusAsync(CancellationToken cancellationToken);

    /// <summary>One round of the watch. The worker calls it every interval. False when another replica holds the watch.</summary>
    Task<bool> RunAsync(CancellationToken cancellationToken);
}

internal sealed partial class FlockWatch(
    IServiceScopeFactory scopes,
    IOptions<AdvisoriesOptions> options,
    TimeProvider clock,
    ILogger<FlockWatch> logger) : IFlockWatch
{
    /// <summary>The watch's lease, in the advisories schema.</summary>
    public const string Job = "advisories.watch";

    /// <summary>Who the watch acts as in the audit log.</summary>
    public static readonly PersonRef Watcher = new("flock:watch", "flock watch (hourly)");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// How long a replica holds the watch: half a round longer than the interval, so the holder renews it
    /// each round and, if it goes away, another replica takes over within two rounds.
    /// </summary>
    internal static TimeSpan LeaseFor(TimeSpan interval) => interval + (interval / 2);

    public async Task<WatchStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var state = await scope.ServiceProvider.GetRequiredService<IWatchStateRepository>().GetAsync(cancellationToken);
        return new WatchStatus(
            options.Value.Watch,
            options.Value.WatchInterval,
            state?.LastRunAt,
            state?.LastResult is { } result ? JsonSerializer.Deserialize<ScanResult>(result, Json) : null,
            state?.FailingSince,
            state?.Failure);
    }

    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var lease = scope.ServiceProvider.GetRequiredKeyedService<IJobLease>(AdvisoriesDbContext.Schema);
        if (!await lease.TryClaimAsync(Job, LeaseFor(options.Value.WatchInterval), cancellationToken))
        {
            LogHeldElsewhere(logger);
            return false;
        }

        var scanned = await scope.ServiceProvider.GetRequiredService<IAdvisoryService>().ScanAsync(Watcher, cancellationToken);
        var now = clock.GetUtcNow();
        var states = scope.ServiceProvider.GetRequiredService<IWatchStateRepository>();
        var state = await states.GetAsync(cancellationToken) ?? new WatchStateRecord();
        var startedFailing = !scanned.IsSuccess && state.FailingSince is null;
        state.LastRunAt = now;
        if (scanned.IsSuccess)
        {
            state.LastResult = JsonSerializer.Serialize(scanned.Value, Json);
            state.FailingSince = null;
            state.Failure = null;
        }
        else
        {
            state.FailingSince ??= now;
            state.Failure = scanned.Error!.Message.Length > 2000 ? scanned.Error.Message[..2000] : scanned.Error.Message;
        }

        await states.SaveAsync(state, cancellationToken);
        if (scanned.IsSuccess)
        {
            // Good news, once each: a release that fixes a quarantined version.
            await scope.ServiceProvider.GetRequiredService<IWatchNotices>().RaiseFixesAsync(cancellationToken);
        }

        if (startedFailing)
        {
            LogFailing(logger, scanned.Error!.Message);
            await scope.ServiceProvider.GetRequiredService<IEventPublisher>().PublishAsync(AdvisoryService.EventSource, new WatchFailed(scanned.Error.Message, now), cancellationToken);
        }

        return true;
    }

    [LoggerMessage(EventId = 7010, Level = LogLevel.Error, Message = "The watch couldn't scan the flock: {Reason}. It will try again next round.")]
    private static partial void LogFailing(ILogger logger, string reason);

    [LoggerMessage(EventId = 7012, Level = LogLevel.Debug, Message = "Another replica holds the watch; this one skips the round")]
    private static partial void LogHeldElsewhere(ILogger logger);
}

/// <summary>Runs the watch every <see cref="AdvisoriesOptions.WatchInterval"/>, starting one interval after flock starts.</summary>
internal sealed partial class FlockWatchWorker(
    IFlockWatch watch,
    IOptions<AdvisoriesOptions> options,
    TimeProvider clock,
    ILogger<FlockWatchWorker> logger) : BackgroundService
{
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
                await Task.Delay(options.Value.WatchInterval, clock, stoppingToken);
                await watch.RunAsync(stoppingToken);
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

    [LoggerMessage(EventId = 7011, Level = LogLevel.Error, Message = "A round of the watch failed unexpectedly; it will run again next interval")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
