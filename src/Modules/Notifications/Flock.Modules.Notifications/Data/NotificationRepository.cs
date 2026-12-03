using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Notifications.Data;

/// <summary>Data access for notifications. Services use this, never the DbContext directly.</summary>
public interface INotificationRepository
{
    /// <summary>True when the same kind of notification about the same subject went to the same audience since <paramref name="since"/>.</summary>
    Task<bool> SentSinceAsync(string kind, string audience, string subject, DateTimeOffset since, CancellationToken cancellationToken);

    Task AddAsync(IReadOnlyList<NotificationRecord> notifications, IReadOnlyList<WebhookDeliveryRecord> deliveries, CancellationToken cancellationToken);

    /// <summary>Notifications for any of these audiences, newest first, with whether the person read each.</summary>
    Task<IReadOnlyList<(NotificationRecord Notification, bool Read)>> ListAsync(IReadOnlyCollection<string> audiences, string personId, int take, CancellationToken cancellationToken);

    Task<int> CountUnreadAsync(IReadOnlyCollection<string> audiences, string personId, CancellationToken cancellationToken);

    /// <summary>Marks these notifications read (or all of the audiences' when <paramref name="ids"/> is null).</summary>
    Task<int> MarkReadAsync(IReadOnlyCollection<string> audiences, string personId, IReadOnlyCollection<Guid>? ids, DateTimeOffset at, CancellationToken cancellationToken);

    Task<IReadOnlyList<(WebhookDeliveryRecord Delivery, NotificationRecord Notification)>> DueDeliveriesAsync(DateTimeOffset now, int take, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);
}

internal sealed class NotificationRepository(NotificationsDbContext db) : INotificationRepository
{
    public Task<bool> SentSinceAsync(string kind, string audience, string subject, DateTimeOffset since, CancellationToken cancellationToken) =>
        db.Notifications.AsNoTracking().AnyAsync(n => n.Kind == kind && n.Audience == audience && n.Subject == subject && n.CreatedAtMs >= since.ToUnixTimeMilliseconds(), cancellationToken);

    public async Task AddAsync(IReadOnlyList<NotificationRecord> notifications, IReadOnlyList<WebhookDeliveryRecord> deliveries, CancellationToken cancellationToken)
    {
        db.Notifications.AddRange(notifications);
        db.Deliveries.AddRange(deliveries);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<(NotificationRecord Notification, bool Read)>> ListAsync(IReadOnlyCollection<string> audiences, string personId, int take, CancellationToken cancellationToken)
    {
        var rows = await db.Notifications.AsNoTracking()
            .Where(n => audiences.Contains(n.Audience))
            .OrderByDescending(n => n.CreatedAtMs)
            .Take(take)
            .Select(n => new { Notification = n, Read = db.Reads.Any(r => r.NotificationId == n.Id && r.PersonId == personId) })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => (r.Notification, r.Read))];
    }

    public Task<int> CountUnreadAsync(IReadOnlyCollection<string> audiences, string personId, CancellationToken cancellationToken) =>
        db.Notifications.AsNoTracking()
            .CountAsync(n => audiences.Contains(n.Audience) && !db.Reads.Any(r => r.NotificationId == n.Id && r.PersonId == personId), cancellationToken);

    public async Task<int> MarkReadAsync(IReadOnlyCollection<string> audiences, string personId, IReadOnlyCollection<Guid>? ids, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var unread = await db.Notifications.AsNoTracking()
            .Where(n => audiences.Contains(n.Audience) && !db.Reads.Any(r => r.NotificationId == n.Id && r.PersonId == personId))
            .Where(n => ids == null || ids.Contains(n.Id))
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);
        db.Reads.AddRange(unread.Select(id => new NotificationReadRecord { NotificationId = id, PersonId = personId, ReadAt = at }));
        await db.SaveChangesAsync(cancellationToken);
        return unread.Count;
    }

    public async Task<IReadOnlyList<(WebhookDeliveryRecord Delivery, NotificationRecord Notification)>> DueDeliveriesAsync(DateTimeOffset now, int take, CancellationToken cancellationToken)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        var due = await db.Deliveries
            .Where(d => !d.GaveUp && d.DeliveredAt == null && d.NextAttemptAtMs <= nowMs)
            .OrderBy(d => d.NextAttemptAtMs)
            .Take(take)
            .ToListAsync(cancellationToken);
        var ids = due.Select(d => d.NotificationId).ToList();
        var notifications = await db.Notifications.AsNoTracking().Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, cancellationToken);
        return [.. due.Where(d => notifications.ContainsKey(d.NotificationId)).Select(d => (d, notifications[d.NotificationId]))];
    }

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
