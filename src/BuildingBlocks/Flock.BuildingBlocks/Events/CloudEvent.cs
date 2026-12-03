using System.Diagnostics;
using System.Text.Json.Serialization;

namespace Flock.BuildingBlocks.Events;

/// <summary>
/// An integration event raised by one module for others to react to. The event's
/// type name is versioned, for example <c>flock.gateway.package-decision-made.v1</c>.
/// </summary>
public interface IIntegrationEvent
{
    /// <summary>The CloudEvents <c>type</c>, versioned in its last segment.</summary>
    static abstract string EventType { get; }

    /// <summary>The CloudEvents <c>subject</c>, usually a package URL or an entity id.</summary>
    string Subject { get; }
}

/// <summary>
/// The one envelope every integration event travels in. Follows CloudEvents 1.0,
/// plus the <c>correlationid</c> and <c>traceparent</c> extensions.
/// </summary>
public sealed record CloudEvent<TData>(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("time")] DateTimeOffset Time,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("correlationid")] string CorrelationId,
    [property: JsonPropertyName("traceparent")] string? TraceParent,
    [property: JsonPropertyName("data")] TData Data)
    where TData : IIntegrationEvent
{
    [JsonPropertyName("specversion")]
    public string SpecVersion => "1.0";

    [JsonPropertyName("datacontenttype")]
    public string DataContentType => "application/json";

    /// <summary>Wraps <paramref name="data"/> in an envelope stamped with the current trace.</summary>
    public static CloudEvent<TData> Create(string source, TData data, string correlationId, TimeProvider clock) =>
        new(
            Id: Guid.NewGuid().ToString("N"),
            Source: source,
            Type: TData.EventType,
            Time: clock.GetUtcNow(),
            Subject: data.Subject,
            CorrelationId: correlationId,
            TraceParent: Activity.Current?.Id,
            Data: data);
}
