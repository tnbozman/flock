using System.Text.Json;
using Flock.BuildingBlocks.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Flock.BuildingBlocks.Tests;

public sealed class EventPublisherTests
{
    private sealed record SheepCounted(string Subject, int Count) : IIntegrationEvent
    {
        public static string EventType => "flock.test.sheep-counted.v1";
    }

    private sealed class Recorder : IIntegrationEventHandler<SheepCounted>
    {
        public List<CloudEvent<SheepCounted>> Received { get; } = [];

        public Task HandleAsync(CloudEvent<SheepCounted> envelope, CancellationToken cancellationToken)
        {
            Received.Add(envelope);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedCorrelation : ICorrelationContext
    {
        public string CorrelationId => "corr-42";
    }

    [Fact]
    public async Task Delivers_a_CloudEvents_envelope_to_every_handler()
    {
        var first = new Recorder();
        var second = new Recorder();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        var services = new ServiceCollection()
            .AddSingleton<IIntegrationEventHandler<SheepCounted>>(first)
            .AddSingleton<IIntegrationEventHandler<SheepCounted>>(second)
            .BuildServiceProvider();
        var publisher = new InProcessEventPublisher(services, new FixedCorrelation(), clock, NullLogger<InProcessEventPublisher>.Instance);

        await publisher.PublishAsync("/modules/test", new SheepCounted("field-1", 12));

        Assert.Single(first.Received);
        Assert.Single(second.Received);
        var envelope = first.Received[0];
        Assert.Equal("1.0", envelope.SpecVersion);
        Assert.Equal("flock.test.sheep-counted.v1", envelope.Type);
        Assert.Equal("/modules/test", envelope.Source);
        Assert.Equal("field-1", envelope.Subject);
        Assert.Equal("corr-42", envelope.CorrelationId);
        Assert.Equal(clock.GetUtcNow(), envelope.Time);
        Assert.Equal(12, envelope.Data.Count);
    }

    [Fact]
    public void Envelope_serialises_with_CloudEvents_attribute_names()
    {
        var envelope = CloudEvent<SheepCounted>.Create("/modules/test", new SheepCounted("field-1", 3), "corr-1", TimeProvider.System);

        var json = JsonDocument.Parse(JsonSerializer.Serialize(envelope)).RootElement;

        foreach (var name in new[] { "specversion", "id", "source", "type", "time", "subject", "datacontenttype", "correlationid", "data" })
        {
            Assert.True(json.TryGetProperty(name, out _), $"missing {name}");
        }
    }
}
