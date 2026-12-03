using Flock.BuildingBlocks.Events;
using Flock.Modules.Advisories.Contracts;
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
/// </summary>
public interface IFlockWatch
{
    WatchStatus Status { get; }

    /// <summary>One round of the watch. The worker calls it every interval.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}

internal sealed partial class FlockWatch(
    IServiceScopeFactory scopes,
    IOptions<AdvisoriesOptions> options,
    TimeProvider clock,
    ILogger<FlockWatch> logger) : IFlockWatch
{
    /// <summary>Who the watch acts as in the audit log.</summary>
    public static readonly PersonRef Watcher = new("flock:watch", "flock watch (hourly)");

    private readonly Lock _gate = new();
    private DateTimeOffset? _lastRunAt;
    private ScanResult? _lastResult;
    private DateTimeOffset? _failingSince;
    private string? _failure;

    public WatchStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new WatchStatus(options.Value.Watch, options.Value.WatchInterval, _lastRunAt, _lastResult, _failingSince, _failure);
            }
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var scanned = await scope.ServiceProvider.GetRequiredService<IAdvisoryService>().ScanAsync(Watcher, cancellationToken);
        var now = clock.GetUtcNow();
        bool startedFailing;
        lock (_gate)
        {
            _lastRunAt = now;
            startedFailing = !scanned.IsSuccess && _failingSince is null;
            if (scanned.IsSuccess)
            {
                _lastResult = scanned.Value;
                _failingSince = null;
                _failure = null;
            }
            else
            {
                _failingSince ??= now;
                _failure = scanned.Error!.Message;
            }
        }

        if (startedFailing)
        {
            LogFailing(logger, scanned.Error!.Message);
            await scope.ServiceProvider.GetRequiredService<IEventPublisher>().PublishAsync(AdvisoryService.EventSource, new WatchFailed(scanned.Error.Message, now), cancellationToken);
        }
    }

    [LoggerMessage(EventId = 7010, Level = LogLevel.Error, Message = "The watch couldn't scan the flock: {Reason}. It will try again next round.")]
    private static partial void LogFailing(ILogger logger, string reason);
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
