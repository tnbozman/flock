using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Flock.BuildingBlocks.Tests;

/// <summary>
/// Sprint 10: events go through an outbox, so a notification survives the replica that raised it
/// dying mid-request, and a handler that fails is tried again rather than failing the request.
/// </summary>
public sealed class OutboxTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
    private readonly Ledger _ledger = new();

    public sealed record GateOpened(string Subject, string By) : IIntegrationEvent
    {
        public static string EventType => "flock.test.gate-opened.v1";
    }

    /// <summary>What the handlers saw, shared by every replica's container (the outside world).</summary>
    public sealed class Ledger
    {
        public List<string> Seen { get; } = [];

        public int FailuresLeft { get; set; }
    }

    public sealed class Shepherd(Ledger ledger) : IIntegrationEventHandler<GateOpened>
    {
        public Task HandleAsync(CloudEvent<GateOpened> envelope, CancellationToken cancellationToken)
        {
            if (ledger.FailuresLeft > 0)
            {
                ledger.FailuresLeft--;
                throw new InvalidOperationException("the shepherd is out");
            }

            ledger.Seen.Add($"{envelope.Data.Subject} by {envelope.Data.By} ({envelope.CorrelationId})");
            return Task.CompletedTask;
        }
    }

    private sealed class FixedCorrelation : ICorrelationContext
    {
        public string CorrelationId => "corr-7";
    }

    private sealed class SqliteConfigurator(SqliteConnection connection) : IDatabaseConfigurator
    {
        public void Configure(DbContextOptionsBuilder options, string schema) => options.UseSqlite(connection);
    }

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var provider = Replica();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<EventsDbContext>().Database.EnsureCreatedAsync();
    }

    public Task DisposeAsync() => _connection.DisposeAsync().AsTask();

    /// <summary>One replica's container, on the shared database.</summary>
    private ServiceProvider Replica()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Events:Outbox:PollInterval"] = "00:00:05",
            ["Events:Outbox:Grace"] = "00:00:30",
            ["Events:Outbox:MaxAttempts"] = "3",
        }).Build();
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(_clock)
            .AddSingleton<IDatabaseConfigurator>(new SqliteConfigurator(_connection))
            .AddSingleton<ICorrelationContext, FixedCorrelation>()
            .AddSingleton(_ledger)
            .AddScoped<IIntegrationEventHandler<GateOpened>, Shepherd>();
        services.AddEventOutbox(configuration);
        return services.BuildServiceProvider();
    }

    private static async Task PublishAsync(ServiceProvider replica, string subject)
    {
        await using var scope = replica.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IEventPublisher>().PublishAsync("/test", new GateOpened(subject, "lead"));
    }

    private async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var replica = Replica();
        await using var scope = replica.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<EventsDbContext>().Outbox.AsNoTracking().ToListAsync();
    }

    [Fact]
    public async Task An_event_is_written_down_then_delivered_at_once_in_the_request_that_raised_it()
    {
        await using var replica = Replica();

        await PublishAsync(replica, "npm/left-pad");

        Assert.Equal(["npm/left-pad by lead (corr-7)"], _ledger.Seen);
        var message = Assert.Single(await OutboxAsync());
        Assert.Equal("flock.test.gate-opened.v1", message.Type);
        Assert.NotNull(message.DeliveredAtMs);
        Assert.Equal(0, await replica.GetRequiredService<OutboxDispatcher>().DispatchDueAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_failing_handler_does_not_fail_the_request_and_is_tried_again_with_backoff()
    {
        await using var replica = Replica();
        _ledger.FailuresLeft = 1;

        await PublishAsync(replica, "npm/left-pad");

        Assert.Empty(_ledger.Seen);
        var failed = Assert.Single(await OutboxAsync());
        Assert.Equal(1, failed.Attempts);
        Assert.Contains("the shepherd is out", failed.LastError, StringComparison.Ordinal);

        var dispatcher = replica.GetRequiredService<OutboxDispatcher>();
        Assert.Equal(0, await dispatcher.DispatchDueAsync(CancellationToken.None));
        _clock.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(1, await dispatcher.DispatchDueAsync(CancellationToken.None));
        Assert.Equal(["npm/left-pad by lead (corr-7)"], _ledger.Seen);
    }

    [Fact]
    public async Task An_event_whose_replica_died_before_delivering_it_is_delivered_once_by_another_replica()
    {
        // The first replica wrote the delivery down and died before making it.
        await using (var dying = Replica())
        {
            await using var scope = dying.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
            var envelope = CloudEvent<GateOpened>.Create("/test", new GateOpened("pypi/requests", "lead"), "corr-9", _clock);
            db.Outbox.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                EventId = envelope.Id,
                Type = envelope.Type,
                Handler = typeof(Shepherd).FullName!,
                Envelope = System.Text.Json.JsonSerializer.Serialize(envelope, OutboxJson.Options),
                CreatedAtMs = _clock.GetUtcNow().ToUnixTimeMilliseconds(),
                DueAtMs = _clock.GetUtcNow().AddSeconds(30).ToUnixTimeMilliseconds(),
            });
            await db.SaveChangesAsync();
        }

        await using var b = Replica();
        await using var c = Replica();
        Assert.Equal(0, await b.GetRequiredService<OutboxDispatcher>().DispatchDueAsync(CancellationToken.None));

        _clock.Advance(TimeSpan.FromSeconds(31));
        var delivered = await b.GetRequiredService<OutboxDispatcher>().DispatchDueAsync(CancellationToken.None)
            + await c.GetRequiredService<OutboxDispatcher>().DispatchDueAsync(CancellationToken.None);

        Assert.Equal(1, delivered);
        Assert.Equal(["pypi/requests by lead (corr-9)"], _ledger.Seen);
    }

    [Fact]
    public async Task A_delivery_that_keeps_failing_is_given_up_after_the_last_attempt()
    {
        await using var replica = Replica();
        _ledger.FailuresLeft = 10;
        await PublishAsync(replica, "npm/left-pad");
        var dispatcher = replica.GetRequiredService<OutboxDispatcher>();

        for (var i = 0; i < 5; i++)
        {
            _clock.Advance(TimeSpan.FromHours(1));
            await dispatcher.DispatchDueAsync(CancellationToken.None);
        }

        var message = Assert.Single(await OutboxAsync());
        Assert.True(message.GaveUp);
        Assert.Equal(3, message.Attempts);
        Assert.Null(message.DeliveredAtMs);
        Assert.Empty(_ledger.Seen);
    }

    [Fact]
    public async Task Delivered_events_are_cleared_once_past_retention()
    {
        await using var replica = Replica();
        await PublishAsync(replica, "npm/left-pad");

        _clock.Advance(TimeSpan.FromDays(8));
        await replica.GetRequiredService<OutboxDispatcher>().DispatchDueAsync(CancellationToken.None);

        Assert.Empty(await OutboxAsync());
    }
}
