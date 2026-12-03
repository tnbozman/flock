using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Flock.BuildingBlocks.Events;

/// <summary>Reacts to one integration event type. Lives in the consuming module.</summary>
public interface IIntegrationEventHandler<TEvent>
    where TEvent : IIntegrationEvent
{
    Task HandleAsync(CloudEvent<TEvent> envelope, CancellationToken cancellationToken);
}

/// <summary>Supplies the correlation id for the current unit of work.</summary>
public interface ICorrelationContext
{
    string CorrelationId { get; }
}

/// <summary>Publishes integration events. Modules depend on this, never on each other.</summary>
public interface IEventPublisher
{
    Task PublishAsync<TEvent>(string source, TEvent data, CancellationToken cancellationToken = default)
        where TEvent : IIntegrationEvent;
}

/// <summary>
/// Delivers events in process to every registered handler. A transactional outbox
/// replaces direct delivery once a module needs its state change and its event to
/// commit together.
/// </summary>
public sealed partial class InProcessEventPublisher(
    IServiceProvider services,
    ICorrelationContext correlation,
    TimeProvider clock,
    ILogger<InProcessEventPublisher> logger) : IEventPublisher
{
    public async Task PublishAsync<TEvent>(string source, TEvent data, CancellationToken cancellationToken = default)
        where TEvent : IIntegrationEvent
    {
        var envelope = CloudEvent<TEvent>.Create(source, data, correlation.CorrelationId, clock);
        var handlers = services.GetServices<IIntegrationEventHandler<TEvent>>().ToList();
        LogPublished(logger, envelope.Type, envelope.Id, envelope.Subject, envelope.CorrelationId, handlers.Count);
        foreach (var handler in handlers)
        {
            await handler.HandleAsync(envelope, cancellationToken);
        }
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Published {EventType} {EventId} for {Subject} (correlation {CorrelationId}) to {HandlerCount} handlers")]
    private static partial void LogPublished(ILogger logger, string eventType, string eventId, string subject, string correlationId, int handlerCount);
}
