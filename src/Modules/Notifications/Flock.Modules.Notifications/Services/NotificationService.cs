using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Notifications.Contracts;
using Flock.Modules.Notifications.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Notifications.Services;

/// <summary>Settings under <c>Notifications</c>.</summary>
public sealed class NotificationsOptions
{
    public const string Section = "Notifications";

    /// <summary>The web app's address, for links in webhook messages, such as <c>https://flock.example.com/</c>.</summary>
    public Uri? WebBaseUrl { get; set; }

    /// <summary>How long a notification about the same thing to the same people is held back as a repeat.</summary>
    public TimeSpan RepeatWindow { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Webhooks every notification (or the kinds listed) is sent to, by name.</summary>
    public Dictionary<string, WebhookOptions> Webhooks { get; } = new(StringComparer.Ordinal);
}

/// <summary>One webhook: where to send, in which shape, and which kinds.</summary>
public sealed class WebhookOptions
{
    /// <summary>The URL to POST to. Treat it as a secret: chat webhooks carry their credential in the URL.</summary>
    public Uri? Url { get; set; }

    /// <summary><c>cloudevents</c> (a CloudEvents 1.0 JSON event) or <c>slack</c> (<c>{"text": ...}</c>, which Slack, Mattermost and Rocket.Chat accept).</summary>
    public string Format { get; set; } = "cloudevents";

    /// <summary>The kinds to send (see <see cref="NotificationKinds"/>). Empty sends every kind except the opt-in ones (<see cref="NotificationKinds.OptIn"/>).</summary>
    public IList<string> Kinds { get; } = [];

    /// <summary>
    /// A shared secret. When set, every delivery is signed the Standard Webhooks way (https://www.standardwebhooks.com):
    /// <c>webhook-id</c>, <c>webhook-timestamp</c> and <c>webhook-signature</c> (<c>v1,</c> and a base64 HMAC-SHA256 over
    /// <c>id.timestamp.body</c>). A <c>whsec_</c> prefix means the rest is the key in base64; otherwise the key is the
    /// secret's UTF-8 bytes. Keep it in a secret store, like <see cref="Url"/>.
    /// </summary>
    public string? Secret { get; set; }
}

/// <summary>Who a notification is for.</summary>
public abstract record Audience
{
    public abstract string Key { get; }
}

/// <summary>One person, by their stable id (<see cref="PersonRef.Id"/>).</summary>
public sealed record PersonAudience(string PersonId) : Audience
{
    public override string Key => $"person:{PersonId}";
}

/// <summary>Everyone holding a role, such as <see cref="FlockRoles.CyberLead"/>.</summary>
public sealed record RoleAudience(string Role) : Audience
{
    public override string Key => $"role:{Role}";
}

/// <summary>
/// Everyone in a team, or only those in it who hold <see cref="Role"/> (such as the team's leads).
/// Membership is looked up when people read their notifications, so it follows provisioning.
/// </summary>
public sealed record TeamAudience(Guid TeamId, string? Role = null) : Audience
{
    public override string Key => Role is null ? $"team:{TeamId}" : $"team:{TeamId}:{Role}";
}

/// <summary>Nobody's inbox: the notification goes to webhooks only.</summary>
public sealed record WebhooksOnlyAudience : Audience
{
    public override string Key => "webhooks";
}

/// <summary>A notification to raise.</summary>
public sealed record NotificationDraft(string Kind, string Subject, string Title, string Body, string? Link);

/// <summary>A notification as a person sees it.</summary>
public sealed record NotificationView(Guid Id, string Kind, string Title, string Body, string? Link, string Subject, DateTimeOffset CreatedAt, bool Read, bool ForRole);

/// <summary>A person's notifications, newest first, and how many they haven't read.</summary>
public sealed record Inbox(IReadOnlyList<NotificationView> Items, int Unread);

/// <summary>Raises notifications for people and roles, and reads a person's inbox.</summary>
public interface INotificationService
{
    /// <summary>Raises one notification for each audience, skipping repeats, and queues it for every matching webhook.</summary>
    /// <returns>How many were raised.</returns>
    Task<int> RaiseAsync(NotificationDraft draft, IEnumerable<Audience> audiences, CancellationToken cancellationToken);

    Task<Inbox> InboxAsync(PersonRef person, IReadOnlyCollection<string> roles, CancellationToken cancellationToken);

    /// <summary>Marks the person's notifications read: these ones, or all of them when <paramref name="ids"/> is null.</summary>
    Task<int> MarkReadAsync(PersonRef person, IReadOnlyCollection<string> roles, IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken);
}

internal sealed partial class NotificationService(
    INotificationRepository repository,
    ISender sender,
    IOptions<NotificationsOptions> options,
    TimeProvider clock,
    ILogger<NotificationService> logger) : INotificationService
{
    private const int InboxSize = 100;

    public async Task<int> RaiseAsync(NotificationDraft draft, IEnumerable<Audience> audiences, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var raised = new List<NotificationRecord>();
        foreach (var audience in audiences.DistinctBy(a => a.Key))
        {
            if (await repository.SentSinceAsync(draft.Kind, audience.Key, draft.Subject, now - options.Value.RepeatWindow, cancellationToken))
            {
                continue;
            }

            raised.Add(new NotificationRecord
            {
                Id = Guid.NewGuid(),
                Kind = draft.Kind,
                Audience = audience.Key,
                Title = Clip(draft.Title, 256),
                Body = Clip(draft.Body, 2048),
                Link = draft.Link,
                Subject = Clip(draft.Subject, 640),
                CreatedAt = now,
                CreatedAtMs = now.ToUnixTimeMilliseconds(),
            });
        }

        if (raised.Count == 0)
        {
            return 0;
        }

        // A webhook gets each notification once, however many people it's for.
        var webhooks = options.Value.Webhooks
            .Where(w => w.Value.Url is not null && (w.Value.Kinds.Count == 0
                ? !NotificationKinds.OptIn.Contains(draft.Kind, StringComparer.Ordinal)
                : w.Value.Kinds.Contains(draft.Kind, StringComparer.Ordinal)))
            .Select(w => new WebhookDeliveryRecord
            {
                Id = Guid.NewGuid(),
                NotificationId = raised[0].Id,
                Webhook = w.Key,
                NextAttemptAt = now,
                NextAttemptAtMs = now.ToUnixTimeMilliseconds(),
            })
            .ToList();
        await repository.AddAsync(raised, webhooks, cancellationToken);
        LogRaised(logger, draft.Kind, draft.Subject, raised.Count, webhooks.Count);
        return raised.Count;
    }

    public async Task<Inbox> InboxAsync(PersonRef person, IReadOnlyCollection<string> roles, CancellationToken cancellationToken)
    {
        var audiences = await AudiencesAsync(person, roles, cancellationToken);
        var items = await repository.ListAsync(audiences, person.Id, InboxSize, cancellationToken);
        var unread = await repository.CountUnreadAsync(audiences, person.Id, cancellationToken);
        return new Inbox(
            [.. items.Select(i => new NotificationView(i.Notification.Id, i.Notification.Kind, i.Notification.Title, i.Notification.Body, i.Notification.Link,
                i.Notification.Subject, i.Notification.CreatedAt, i.Read, !i.Notification.Audience.StartsWith("person:", StringComparison.Ordinal)))],
            unread);
    }

    public async Task<int> MarkReadAsync(PersonRef person, IReadOnlyCollection<string> roles, IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken) =>
        await repository.MarkReadAsync(await AudiencesAsync(person, roles, cancellationToken), person.Id, ids, clock.GetUtcNow(), cancellationToken);

    /// <summary>Everything addressed to the person: them, their roles, their teams, and their roles within their teams.</summary>
    private async Task<string[]> AudiencesAsync(PersonRef person, IReadOnlyCollection<string> roles, CancellationToken cancellationToken)
    {
        var teams = await sender.SendAsync(new GetTeamsOf(person.Id), cancellationToken);
        return
        [
            new PersonAudience(person.Id).Key,
            .. roles.Select(r => new RoleAudience(r).Key),
            .. teams.Select(t => new TeamAudience(t.Id).Key),
            .. teams.SelectMany(t => roles.Select(r => new TeamAudience(t.Id, r).Key)),
        ];
    }

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";

    [LoggerMessage(EventId = 8001, Level = LogLevel.Information, Message = "Raised {Kind} about {Subject} for {Count} audiences, {Webhooks} webhooks")]
    private static partial void LogRaised(ILogger logger, string kind, string subject, int count, int webhooks);
}
