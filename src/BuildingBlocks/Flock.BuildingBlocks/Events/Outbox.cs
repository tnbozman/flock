using System.Diagnostics.Metrics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Flock.BuildingBlocks.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.BuildingBlocks.Events;

/// <summary>Settings under <c>Events:Outbox</c>.</summary>
public sealed class OutboxOptions
{
    public const string Section = "Events:Outbox";

    /// <summary>How often each replica looks for deliveries that are due.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the replica that raised an event has to deliver it itself before any replica may.
    /// Also how long a replica holds a delivery it has picked up.
    /// </summary>
    public TimeSpan Grace { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Attempts before a delivery is given up (and logged as an error).</summary>
    public int MaxAttempts { get; set; } = 12;

    /// <summary>How long delivered events are kept, for troubleshooting.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Deliveries picked up in one round.</summary>
    public int BatchSize { get; set; } = 50;
}

/// <summary>
/// One event on its way to one handler. Written before the handler runs, so the delivery survives
/// the replica that raised the event dying mid-request: another replica delivers it.
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }

    /// <summary>The CloudEvents <c>id</c>. Every handler of one event shares it.</summary>
    public required string EventId { get; set; }

    /// <summary>The CloudEvents <c>type</c>, such as <c>flock.review.tree-approved.v1</c>.</summary>
    public required string Type { get; set; }

    /// <summary>The handler's type name. A handler that no longer exists can't be delivered to.</summary>
    public required string Handler { get; set; }

    /// <summary>The whole CloudEvents envelope as JSON.</summary>
    public required string Envelope { get; set; }

    public long CreatedAtMs { get; set; }

    /// <summary>When any replica may (re)try it, in Unix milliseconds. Pushed forward while a replica holds it.</summary>
    public long DueAtMs { get; set; }

    public int Attempts { get; set; }

    public long? DeliveredAtMs { get; set; }

    public bool GaveUp { get; set; }

    public string? LastError { get; set; }
}

/// <summary>
/// The event outbox. Owns the <c>events</c> schema: shared plumbing, not a module, so no module
/// reads it and it holds nothing but deliveries in flight (and recent ones, for troubleshooting).
/// </summary>
public sealed class EventsDbContext(DbContextOptions<EventsDbContext> options) : DbContext(options)
{
    public const string Schema = "events";

    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox");
            e.HasKey(x => x.Id);
            e.Property(x => x.EventId).HasMaxLength(64);
            e.Property(x => x.Type).HasMaxLength(128);
            e.Property(x => x.Handler).HasMaxLength(256);
            e.Property(x => x.LastError).HasMaxLength(2048);
            e.HasIndex(x => new { x.DeliveredAtMs, x.GaveUp, x.DueAtMs });
        });
    }
}

/// <summary>The event types handlers are registered for, by CloudEvents <c>type</c>, so a stored envelope can be read back.</summary>
public sealed class EventTypeRegistry
{
    private readonly Dictionary<string, Type> _types = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Types => _types.Keys;

    public void Add(Type eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        var name = eventType.GetProperty(nameof(IIntegrationEvent.EventType), BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as string
            ?? throw new InvalidOperationException($"{eventType.Name} has no static EventType.");
        _types[name] = eventType;
    }

    public Type? Find(string type) => _types.GetValueOrDefault(type);
}

/// <summary>Counters for the outbox, under the <c>Flock.Events</c> meter.</summary>
public sealed class OutboxMetrics : IDisposable
{
    public const string MeterName = "Flock.Events";
    private readonly Meter _meter = new(MeterName);

    public OutboxMetrics()
    {
        Published = _meter.CreateCounter<long>("flock.events.published", "{event}", "Integration events raised.");
        Delivered = _meter.CreateCounter<long>("flock.events.delivered", "{delivery}", "Deliveries of an event to a handler that succeeded.");
        Failed = _meter.CreateCounter<long>("flock.events.failed", "{delivery}", "Deliveries that failed and will be retried.");
        GaveUp = _meter.CreateCounter<long>("flock.events.gave_up", "{delivery}", "Deliveries given up after too many attempts.");
        Recovered = _meter.CreateCounter<long>("flock.events.recovered", "{delivery}", "Deliveries made by the outbox rather than the replica that raised the event.");
    }

    public Counter<long> Published { get; }

    public Counter<long> Delivered { get; }

    public Counter<long> Failed { get; }

    public Counter<long> GaveUp { get; }

    public Counter<long> Recovered { get; }

    public void Dispose() => _meter.Dispose();
}

/// <summary>
/// Publishes through the outbox: each delivery is written down first, then made at once, in the
/// request that raised the event, as before. A delivery that fails, or never happens because the
/// replica died, is retried by <see cref="OutboxDispatcher"/> on any replica, with backoff. Handlers
/// may therefore see an event more than once, and must be idempotent.
/// </summary>
public sealed partial class OutboxEventPublisher(
    IServiceProvider services,
    EventsDbContext db,
    ICorrelationContext correlation,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    OutboxMetrics metrics,
    ILogger<OutboxEventPublisher> logger) : IEventPublisher
{
    public async Task PublishAsync<TEvent>(string source, TEvent data, CancellationToken cancellationToken = default)
        where TEvent : IIntegrationEvent
    {
        var envelope = CloudEvent<TEvent>.Create(source, data, correlation.CorrelationId, clock);
        var handlers = services.GetServices<IIntegrationEventHandler<TEvent>>().ToList();
        metrics.Published.Add(1, new KeyValuePair<string, object?>("type", envelope.Type));
        LogPublished(logger, envelope.Type, envelope.Id, envelope.Subject, envelope.CorrelationId, handlers.Count);
        if (handlers.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var json = JsonSerializer.Serialize(envelope, OutboxJson.Options);
        var messages = handlers.Select(h => new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = envelope.Id,
            Type = envelope.Type,
            Handler = OutboxJson.HandlerName(h),
            Envelope = json,
            CreatedAtMs = now,
            DueAtMs = now + (long)options.Value.Grace.TotalMilliseconds,
        }).ToList();
        db.Outbox.AddRange(messages);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var message in messages)
        {
            db.Entry(message).State = EntityState.Detached;
        }

        for (var i = 0; i < handlers.Count; i++)
        {
            var message = messages[i];
            try
            {
                await handlers[i].HandleAsync(envelope, cancellationToken);
                await Outbox.DeliveredAsync(db, message.Id, clock, CancellationToken.None);
                metrics.Delivered.Add(1, new KeyValuePair<string, object?>("type", envelope.Type));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The request goes on: the outbox tries again, on any replica, until it's delivered.
                LogDeliveryFailed(logger, ex, envelope.Type, envelope.Id, message.Handler);
                metrics.Failed.Add(1, new KeyValuePair<string, object?>("type", envelope.Type));
                await Outbox.FailedAsync(db, message.Id, 1, ex, clock, options.Value, CancellationToken.None);
            }
        }
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Published {EventType} {EventId} for {Subject} (correlation {CorrelationId}) to {HandlerCount} handlers")]
    private static partial void LogPublished(ILogger logger, string eventType, string eventId, string subject, string correlationId, int handlerCount);

    [LoggerMessage(EventId = 1010, Level = LogLevel.Warning, Message = "Delivering {EventType} {EventId} to {Handler} failed; the outbox will try again")]
    private static partial void LogDeliveryFailed(ILogger logger, Exception exception, string eventType, string eventId, string handler);
}

/// <summary>
/// Delivers what the outbox holds that is due: events whose replica died before delivering them, and
/// deliveries that failed. Runs on every replica; each delivery is claimed with one conditional update,
/// so only one replica makes it. Also clears delivered events once they're past <see cref="OutboxOptions.Retention"/>.
/// </summary>
public sealed partial class OutboxDispatcher(
    IServiceScopeFactory scopes,
    EventTypeRegistry registry,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    OutboxMetrics metrics,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private static readonly MethodInfo DeliverMethod = typeof(OutboxDispatcher).GetMethod(nameof(DeliverAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private DateTimeOffset _lastPruned = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchDueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The database may be briefly unavailable; the next round tries again.
                LogRoundFailed(logger, ex);
            }

            try
            {
                await Task.Delay(options.Value.PollInterval, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One round: delivers what is due now. Returns how many deliveries it made.</summary>
    public async Task<int> DispatchDueAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
        var now = clock.GetUtcNow();
        var nowMs = now.ToUnixTimeMilliseconds();
        var due = await db.Outbox.AsNoTracking()
            .Where(m => m.DeliveredAtMs == null && !m.GaveUp && m.DueAtMs <= nowMs)
            .OrderBy(m => m.DueAtMs)
            .Take(settings.BatchSize)
            .ToListAsync(cancellationToken);

        var delivered = 0;
        foreach (var message in due)
        {
            // Claim it: only the replica whose update matches the due time it read wins.
            var holdUntil = nowMs + (long)settings.Grace.TotalMilliseconds;
            var claimed = await db.Outbox
                .Where(m => m.Id == message.Id && m.DueAtMs == message.DueAtMs && m.DeliveredAtMs == null)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.DueAtMs, holdUntil), cancellationToken);
            if (claimed == 0)
            {
                continue;
            }

            var attempt = message.Attempts + 1;
            var eventType = registry.Find(message.Type);
            try
            {
                if (eventType is null)
                {
                    throw new InvalidOperationException($"No handler is registered for {message.Type} any more.");
                }

                await using var handlerScope = scopes.CreateAsyncScope();
                await (Task)DeliverMethod.MakeGenericMethod(eventType).Invoke(null, [handlerScope.ServiceProvider, message.Handler, message.Envelope, cancellationToken])!;
                await Outbox.DeliveredAsync(db, message.Id, clock, cancellationToken);
                metrics.Delivered.Add(1, new KeyValuePair<string, object?>("type", message.Type));
                metrics.Recovered.Add(1, new KeyValuePair<string, object?>("type", message.Type));
                LogRecovered(logger, message.Type, message.EventId, message.Handler, attempt);
                delivered++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var inner = ex is TargetInvocationException { InnerException: { } e } ? e : ex;
                var gaveUp = eventType is null || attempt >= settings.MaxAttempts;
                await Outbox.FailedAsync(db, message.Id, attempt, inner, clock, settings, cancellationToken, gaveUp);
                if (gaveUp)
                {
                    metrics.GaveUp.Add(1, new KeyValuePair<string, object?>("type", message.Type));
                    LogGaveUp(logger, inner, message.Type, message.EventId, message.Handler, attempt);
                }
                else
                {
                    metrics.Failed.Add(1, new KeyValuePair<string, object?>("type", message.Type));
                    LogRetrying(logger, inner, message.Type, message.EventId, message.Handler, attempt);
                }
            }
        }

        if (now - _lastPruned > TimeSpan.FromMinutes(10))
        {
            _lastPruned = now;
            var before = (now - settings.Retention).ToUnixTimeMilliseconds();
            await db.Outbox.Where(m => m.DeliveredAtMs != null && m.DeliveredAtMs < before).ExecuteDeleteAsync(cancellationToken);
        }

        return delivered;
    }

    private static async Task DeliverAsync<TEvent>(IServiceProvider services, string handlerName, string json, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        var envelope = JsonSerializer.Deserialize<CloudEvent<TEvent>>(json, OutboxJson.Options)
            ?? throw new InvalidOperationException("The stored envelope is empty.");
        var handler = services.GetServices<IIntegrationEventHandler<TEvent>>().FirstOrDefault(h => OutboxJson.HandlerName(h) == handlerName)
            ?? throw new InvalidOperationException($"{handlerName} no longer handles {TEvent.EventType}.");
        await handler.HandleAsync(envelope, cancellationToken);
    }

    [LoggerMessage(EventId = 1011, Level = LogLevel.Information, Message = "The outbox delivered {EventType} {EventId} to {Handler} (attempt {Attempt})")]
    private static partial void LogRecovered(ILogger logger, string eventType, string eventId, string handler, int attempt);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Warning, Message = "The outbox couldn't deliver {EventType} {EventId} to {Handler} (attempt {Attempt}); it will try again")]
    private static partial void LogRetrying(ILogger logger, Exception exception, string eventType, string eventId, string handler, int attempt);

    [LoggerMessage(EventId = 1013, Level = LogLevel.Error, Message = "The outbox gave up delivering {EventType} {EventId} to {Handler} after {Attempt} attempts")]
    private static partial void LogGaveUp(ILogger logger, Exception exception, string eventType, string eventId, string handler, int attempt);

    [LoggerMessage(EventId = 1014, Level = LogLevel.Warning, Message = "An outbox round failed; the next one tries again")]
    private static partial void LogRoundFailed(ILogger logger, Exception exception);
}

/// <summary>Shared bits of the outbox.</summary>
public static class OutboxJson
{
    /// <summary>How envelopes are stored: web casing, enums by name.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    internal static string HandlerName(object handler) => handler.GetType().FullName ?? handler.GetType().Name;
}

internal static class Outbox
{
    public static Task DeliveredAsync(EventsDbContext db, Guid id, TimeProvider clock, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        return db.Outbox.Where(m => m.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.DeliveredAtMs, now), cancellationToken);
    }

    public static Task FailedAsync(EventsDbContext db, Guid id, int attempts, Exception error, TimeProvider clock, OutboxOptions options, CancellationToken cancellationToken, bool gaveUp = false)
    {
        var due = clock.GetUtcNow().Add(Backoff(attempts, options)).ToUnixTimeMilliseconds();
        var message = $"{error.GetType().Name}: {error.Message}";
        message = message.Length > 2000 ? message[..2000] : message;
        return db.Outbox.Where(m => m.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Attempts, attempts)
            .SetProperty(m => m.DueAtMs, due)
            .SetProperty(m => m.LastError, message)
            .SetProperty(m => m.GaveUp, gaveUp), cancellationToken);
    }

    /// <summary>The poll interval, doubling with each attempt, up to an hour.</summary>
    public static TimeSpan Backoff(int attempts, OutboxOptions options)
    {
        var seconds = Math.Min(3600, options.PollInterval.TotalSeconds * Math.Pow(2, Math.Min(attempts, 20)));
        return TimeSpan.FromSeconds(seconds);
    }
}

public static class OutboxServiceCollectionExtensions
{
    /// <summary>
    /// Publishes events through the outbox and delivers what's due in the background. Call it after
    /// every module has registered its handlers: it learns the event types from them.
    /// </summary>
    public static IServiceCollection AddEventOutbox(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxOptions.Section));
        services.AddModuleDbContext<EventsDbContext>(EventsDbContext.Schema);
        services.AddSingleton<OutboxMetrics>();
        var registry = new EventTypeRegistry();
        foreach (var descriptor in services.ToList())
        {
            if (descriptor.ServiceType.IsGenericType && descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>))
            {
                registry.Add(descriptor.ServiceType.GetGenericArguments()[0]);
            }
        }

        services.AddSingleton(registry);
        services.AddScoped<IEventPublisher, OutboxEventPublisher>();
        services.AddSingleton<OutboxDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatcher>());
        return services;
    }
}
