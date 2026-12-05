using Flock.Agent.Observability;
using Flock.Agent.Runs;

namespace Flock.Agent.Webhooks;

/// <summary>Where flock's webhook posts: <c>POST /events</c>. Signed events are queued and answered at once.</summary>
public static partial class EventEndpoints
{
    /// <summary>flock's notifications are small; anything much bigger isn't one.</summary>
    public const int MaxBody = 64 * 1024;

    public static IEndpointRouteBuilder MapAgentEvents(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/events", ReceiveAsync).DisableAntiforgery();
        return endpoints;
    }

    internal static async Task<IResult> ReceiveAsync(HttpRequest request, WebhookVerifier verifier, EventQueue queue, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger(typeof(EventEndpoints));
        if (request.ContentLength > MaxBody)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > MaxBody)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var body = buffer.ToArray();
        var rejection = verifier.Verify(
            request.Headers[WebhookVerifier.IdHeader],
            request.Headers[WebhookVerifier.TimestampHeader],
            request.Headers[WebhookVerifier.SignatureHeader],
            body);
        if (rejection != WebhookRejection.None)
        {
            AgentTelemetry.Refused.Add(1, new KeyValuePair<string, object?>("reason", rejection.ToString()));
            LogRefused(logger, rejection);
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unsigned or stale event", detail: "The agent acts only on events flock signed in the last five minutes.");
        }

        if (!FlockEvent.TryParse(body, out var flockEvent, out var error))
        {
            AgentTelemetry.Refused.Add(1, new KeyValuePair<string, object?>("reason", "Unreadable"));
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Not a flock event", detail: error);
        }

        switch (queue.TryEnqueue(flockEvent!))
        {
            case QueueResult.Full:
                LogFull(logger, flockEvent!.Id);
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Busy", detail: "Too many events are waiting; flock will retry.");
            case QueueResult.Duplicate:
                return Results.Ok(new { flockEvent!.Id, status = "already-queued" });
            default:
                LogQueued(logger, flockEvent!.Kind, flockEvent.Id);
                return Results.Accepted(value: new { flockEvent.Id, status = "queued" });
        }
    }

    [LoggerMessage(EventId = 13001, Level = LogLevel.Warning, Message = "Refused an event: {Reason}")]
    private static partial void LogRefused(ILogger logger, WebhookRejection reason);

    [LoggerMessage(EventId = 13002, Level = LogLevel.Information, Message = "Queued {Kind} (event {EventId})")]
    private static partial void LogQueued(ILogger logger, string kind, string eventId);

    [LoggerMessage(EventId = 13003, Level = LogLevel.Warning, Message = "The queue is full; asked flock to retry event {EventId}")]
    private static partial void LogFull(ILogger logger, string eventId);
}
