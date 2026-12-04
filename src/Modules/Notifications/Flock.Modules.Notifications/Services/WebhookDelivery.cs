using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Flock.BuildingBlocks.Data;
using Flock.Modules.Notifications.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Notifications.Services;

/// <summary>
/// Sends queued notifications to webhooks. A failed send is tried again after 1, 5, 30 and 120
/// minutes, then given up and logged.
/// </summary>
public interface IWebhookDelivery
{
    /// <summary>Sends every delivery that is due.</summary>
    /// <returns>How many were delivered.</returns>
    Task<int> DeliverDueAsync(CancellationToken cancellationToken);
}

internal sealed partial class WebhookDelivery(
    INotificationRepository repository,
    IHttpClientFactory clients,
    IOptions<NotificationsOptions> options,
    TimeProvider clock,
    ILogger<WebhookDelivery> logger) : IWebhookDelivery
{
    public const string HttpClientName = "flock-notifications-webhooks";
    private const int Batch = 50;
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)];

    public async Task<int> DeliverDueAsync(CancellationToken cancellationToken)
    {
        var delivered = 0;
        foreach (var (delivery, notification) in await repository.DueDeliveriesAsync(clock.GetUtcNow(), Batch, cancellationToken))
        {
            delivery.Attempts++;
            string? error;
            if (!options.Value.Webhooks.TryGetValue(delivery.Webhook, out var webhook) || webhook.Url is null)
            {
                error = "The webhook is no longer configured.";
                delivery.GaveUp = true;
            }
            else
            {
                error = await SendAsync(webhook, notification, cancellationToken);
            }

            var now = clock.GetUtcNow();
            if (error is null)
            {
                delivery.DeliveredAt = now;
                delivery.LastError = null;
                delivered++;
            }
            else
            {
                delivery.LastError = error.Length > 1024 ? error[..1024] : error;
                if (delivery.Attempts > Backoff.Length)
                {
                    delivery.GaveUp = true;
                }

                if (delivery.GaveUp)
                {
                    LogGaveUp(logger, delivery.Webhook, notification.Kind, notification.Subject, error);
                }
                else
                {
                    delivery.NextAttemptAt = now + Backoff[delivery.Attempts - 1];
                    delivery.NextAttemptAtMs = delivery.NextAttemptAt.ToUnixTimeMilliseconds();
                }
            }
        }

        await repository.SaveAsync(cancellationToken);
        return delivered;
    }

    private async Task<string?> SendAsync(WebhookOptions webhook, NotificationRecord notification, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var content = Body(webhook, notification);
            if (!string.IsNullOrEmpty(webhook.Secret))
            {
                await WebhookSignature.SignAsync(content, webhook.Secret, notification.Id.ToString("N"), clock.GetUtcNow(), timeout.Token);
            }

            using var response = await clients.CreateClient(HttpClientName).PostAsync(webhook.Url, content, timeout.Token);
            return response.IsSuccessStatusCode ? null : $"The webhook answered {(int)response.StatusCode}.";
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return $"The webhook couldn't be reached: {ex.Message}";
        }
    }

    internal HttpContent Body(WebhookOptions webhook, NotificationRecord notification)
    {
        var link = notification.Link is { } path && options.Value.WebBaseUrl is { } web ? new Uri(web, path.TrimStart('/')).ToString() : null;
        if (string.Equals(webhook.Format, "slack", StringComparison.OrdinalIgnoreCase))
        {
            var text = $"*{notification.Title}*\n{notification.Body}" + (link is null ? string.Empty : $"\n<{link}|Open in flock>");
            return JsonContent.Create(new JsonObject { ["text"] = text });
        }

        // A structured-mode CloudEvent (https://github.com/cloudevents/spec/blob/v1.0.2/cloudevents/formats/json-format.md).
        var cloudEvent = new JsonObject
        {
            ["specversion"] = "1.0",
            ["id"] = notification.Id.ToString("N"),
            ["source"] = "/flock/notifications",
            ["type"] = $"flock.notifications.{notification.Kind}.v1",
            ["time"] = notification.CreatedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["subject"] = notification.Subject,
            ["datacontenttype"] = "application/json",
            ["data"] = new JsonObject
            {
                ["kind"] = notification.Kind,
                ["title"] = notification.Title,
                ["body"] = notification.Body,
                ["link"] = link ?? notification.Link,
                ["audience"] = notification.Audience,
            },
        };
        var body = JsonContent.Create(cloudEvent);
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/cloudevents+json");
        return body;
    }

    [LoggerMessage(EventId = 8002, Level = LogLevel.Error, Message = "Gave up sending {Kind} about {Subject} to webhook {Webhook}: {Error}")]
    private static partial void LogGaveUp(ILogger logger, string webhook, string kind, string subject, string error);
}

/// <summary>
/// Sends due webhook deliveries every few seconds. One replica sends at a time: they share a lease,
/// so two replicas never pick up the same delivery.
/// </summary>
internal sealed partial class WebhookWorker(IServiceScopeFactory scopes, IOptions<NotificationsOptions> options, TimeProvider clock, ILogger<WebhookWorker> logger) : BackgroundService
{
    /// <summary>The deliverer's lease, in the notifications schema.</summary>
    public const string Job = "notifications.webhooks";

    // Long enough to cover a round of 50 sends; the holder renews it every 10 seconds.
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Webhooks.Count == 0)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredKeyedService<IJobLease>(NotificationsDbContext.Schema).TryClaimAsync(Job, Lease, stoppingToken))
                {
                    await scope.ServiceProvider.GetRequiredService<IWebhookDelivery>().DeliverDueAsync(stoppingToken);
                }

                await Task.Delay(TimeSpan.FromSeconds(10), clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed round must not stop deliveries.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
                await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken);
            }
        }
    }

    [LoggerMessage(EventId = 8003, Level = LogLevel.Error, Message = "A round of webhook deliveries failed; trying again shortly")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
