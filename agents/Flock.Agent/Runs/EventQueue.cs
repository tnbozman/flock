using System.Threading.Channels;
using Flock.Agent.Webhooks;
using Microsoft.Extensions.Options;

namespace Flock.Agent.Runs;

/// <summary>
/// Events waiting for a run on this replica. The webhook is answered as soon as an event is queued, so flock's
/// deliveries never wait on a model. A full queue answers 503, and flock retries later.
/// </summary>
public sealed class EventQueue(IOptions<AgentOptions> options)
{
    private const int Remembered = 1024;
    private readonly Channel<FlockEvent> channel = Channel.CreateBounded<FlockEvent>(new BoundedChannelOptions(Math.Max(1, options.Value.QueueCapacity))
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = false,
    });

    private readonly Queue<string> recentOrder = new();
    private readonly HashSet<string> recent = new(StringComparer.Ordinal);

    public ChannelReader<FlockEvent> Reader => channel.Reader;

    /// <summary>Queues an event, unless this replica saw it recently (flock retried a delivery that did arrive, or raised the same occurrence twice).</summary>
    public QueueResult TryEnqueue(FlockEvent flockEvent)
    {
        lock (recent)
        {
            if (recent.Contains(flockEvent.Occurrence))
            {
                return QueueResult.Duplicate;
            }

            if (!channel.Writer.TryWrite(flockEvent))
            {
                return QueueResult.Full;
            }

            recent.Add(flockEvent.Occurrence);
            recentOrder.Enqueue(flockEvent.Occurrence);
            if (recentOrder.Count > Remembered)
            {
                recent.Remove(recentOrder.Dequeue());
            }

            return QueueResult.Queued;
        }
    }
}

public enum QueueResult
{
    Queued,
    Duplicate,
    Full,
}

/// <summary>Takes queued events and runs their skills, a few at a time.</summary>
public sealed partial class RunWorker(EventQueue queue, IServiceScopeFactory scopes, ILogger<RunWorker> logger) : BackgroundService
{
    private const int Parallel = 4;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => DrainAsync(stoppingToken)));

    private async Task DrainAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var flockEvent in queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ISkillRunner>().HandleAsync(flockEvent, stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    LogFailed(logger, e, flockEvent.Kind, flockEvent.Id);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down. Queued events are dropped; flock is unaffected and people decide as usual.
        }
    }

    [LoggerMessage(EventId = 13301, Level = LogLevel.Error, Message = "Handling {Kind} (event {EventId}) failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, string kind, string eventId);
}
