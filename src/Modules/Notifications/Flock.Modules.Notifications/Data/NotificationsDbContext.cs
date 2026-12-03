using Flock.BuildingBlocks.Data;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Notifications.Data;

/// <summary>
/// One notification for one audience: a person (<c>person:&lt;provider&gt;:&lt;subject&gt;</c>) or
/// everyone holding a role (<c>role:flock.cyber-lead</c>). Rows are only ever added.
/// </summary>
public sealed class NotificationRecord
{
    public Guid Id { get; set; }

    public required string Kind { get; set; }

    public required string Audience { get; set; }

    public required string Title { get; set; }

    public required string Body { get; set; }

    /// <summary>Where in the web app to look, such as <c>/requests/&lt;id&gt;</c>.</summary>
    public string? Link { get; set; }

    /// <summary>What it's about, such as a package URL or a request id. Repeats about the same subject are dropped for a day.</summary>
    public required string Subject { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary><see cref="CreatedAt"/> in Unix milliseconds, for ordering and windows every database can compare.</summary>
    public long CreatedAtMs { get; set; }
}

/// <summary>That a person has read a notification. Role notifications are read per person.</summary>
public sealed class NotificationReadRecord
{
    public Guid NotificationId { get; set; }

    public required string PersonId { get; set; }

    public DateTimeOffset ReadAt { get; set; }
}

/// <summary>A notification on its way to a webhook, retried with backoff until it's delivered or given up.</summary>
public sealed class WebhookDeliveryRecord
{
    public Guid Id { get; set; }

    public Guid NotificationId { get; set; }

    /// <summary>The webhook's name in <c>Notifications:Webhooks</c>.</summary>
    public required string Webhook { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary><see cref="NextAttemptAt"/> in Unix milliseconds, for finding due deliveries in any database.</summary>
    public long NextAttemptAtMs { get; set; }

    public DateTimeOffset? DeliveredAt { get; set; }

    public bool GaveUp { get; set; }

    public string? LastError { get; set; }
}

/// <summary>The Notifications module's data layer. Owns the <c>notifications</c> schema and nothing else.</summary>
public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public const string Schema = "notifications";

    public DbSet<NotificationRecord> Notifications => Set<NotificationRecord>();

    public DbSet<NotificationReadRecord> Reads => Set<NotificationReadRecord>();

    public DbSet<WebhookDeliveryRecord> Deliveries => Set<WebhookDeliveryRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<NotificationRecord>(e =>
        {
            e.ToTable("notifications");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(64);
            e.Property(x => x.Audience).HasMaxLength(340);
            e.Property(x => x.Title).HasMaxLength(256);
            e.Property(x => x.Body).HasMaxLength(2048);
            e.Property(x => x.Link).HasMaxLength(1024);
            e.Property(x => x.Subject).HasMaxLength(640);
            e.HasIndex(x => new { x.Audience, x.CreatedAtMs });
            e.HasIndex(x => new { x.Kind, x.Subject, x.CreatedAtMs });
        });
        modelBuilder.Entity<NotificationReadRecord>(e =>
        {
            e.ToTable("reads");
            e.HasKey(x => new { x.NotificationId, x.PersonId });
            e.Property(x => x.PersonId).HasMaxLength(330);
        });
        modelBuilder.Entity<WebhookDeliveryRecord>(e =>
        {
            e.ToTable("webhook_deliveries");
            e.HasKey(x => x.Id);
            e.Property(x => x.Webhook).HasMaxLength(64);
            e.Property(x => x.LastError).HasMaxLength(1024);
            e.HasIndex(x => new { x.GaveUp, x.NextAttemptAtMs });
        });
        modelBuilder.HasJobLeases("webhook_leases");
    }
}
