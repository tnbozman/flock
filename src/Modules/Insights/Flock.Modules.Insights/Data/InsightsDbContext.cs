using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Insights.Data;

/// <summary>
/// One line of the audit trail: an integration event, who caused it and what it means, in words.
/// Rows are only ever added, and an event is recorded once however often it is delivered.
/// </summary>
public sealed class AuditEntryRecord
{
    /// <summary>The CloudEvents <c>id</c>.</summary>
    public required string EventId { get; set; }

    /// <summary>The CloudEvents <c>type</c>, such as <c>flock.review.tree-approved.v1</c>.</summary>
    public required string Type { get; set; }

    public required string Source { get; set; }

    public required string Subject { get; set; }

    /// <summary>Who or what caused it: a person's name, <c>the gate</c>, <c>the nightly head count</c>.</summary>
    public required string Actor { get; set; }

    /// <summary>What happened, in a sentence.</summary>
    public required string Summary { get; set; }

    /// <summary>The event's data, as JSON.</summary>
    public required string Data { get; set; }

    public required string CorrelationId { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary><see cref="OccurredAt"/> in Unix milliseconds, for windows and paging every database can compare.</summary>
    public long OccurredAtMs { get; set; }
}

/// <summary>A request that needed a decision, as Insights saw it arrive and be decided.</summary>
public sealed class RequestFactRecord
{
    public Guid RequestId { get; set; }

    public required string Ecosystem { get; set; }

    public required string Project { get; set; }

    public required string RequestedBy { get; set; }

    public long SubmittedAtMs { get; set; }

    /// <summary>The highest tier among its versions on arrival, if the vet check gave one.</summary>
    public string? Tier { get; set; }

    public int ToReviewCount { get; set; }

    public int BlockedCount { get; set; }

    /// <summary><c>Pending</c>, <c>Approved</c> or <c>Rejected</c>.</summary>
    public required string Outcome { get; set; }

    public string? DecidedBy { get; set; }

    public long? DecidedAtMs { get; set; }

    /// <summary>Approved by flock's own policy (a green tree) rather than a person.</summary>
    public bool AutoApproved { get; set; }

    public string? Reason { get; set; }
}

/// <summary>One version on a request that needed a decision, with the tier and signals the vet check gave it.</summary>
public sealed class ItemFactRecord
{
    public Guid Id { get; set; }

    public Guid RequestId { get; set; }

    public required string Name { get; set; }

    public required string Version { get; set; }

    public required string Tier { get; set; }

    /// <summary>Signal codes, separated by spaces.</summary>
    public required string Signals { get; set; }

    public bool Direct { get; set; }
}

/// <summary>The Insights module's data layer. Owns the <c>insights</c> schema and nothing else.</summary>
public sealed class InsightsDbContext(DbContextOptions<InsightsDbContext> options) : DbContext(options)
{
    public const string Schema = "insights";

    public DbSet<AuditEntryRecord> Audit => Set<AuditEntryRecord>();

    public DbSet<RequestFactRecord> Requests => Set<RequestFactRecord>();

    public DbSet<ItemFactRecord> Items => Set<ItemFactRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<AuditEntryRecord>(e =>
        {
            e.ToTable("audit_entries");
            e.HasKey(x => x.EventId);
            e.Property(x => x.EventId).HasMaxLength(64);
            e.Property(x => x.Type).HasMaxLength(128);
            e.Property(x => x.Source).HasMaxLength(128);
            e.Property(x => x.Subject).HasMaxLength(640);
            e.Property(x => x.Actor).HasMaxLength(256);
            e.Property(x => x.Summary).HasMaxLength(2048);
            e.Property(x => x.CorrelationId).HasMaxLength(128);
            e.HasIndex(x => x.OccurredAtMs);
            e.HasIndex(x => new { x.Type, x.OccurredAtMs });
            e.HasIndex(x => x.Subject);
        });
        modelBuilder.Entity<RequestFactRecord>(e =>
        {
            e.ToTable("request_facts");
            e.HasKey(x => x.RequestId);
            e.Property(x => x.Ecosystem).HasMaxLength(32);
            e.Property(x => x.Project).HasMaxLength(200);
            e.Property(x => x.RequestedBy).HasMaxLength(256);
            e.Property(x => x.Tier).HasMaxLength(16);
            e.Property(x => x.Outcome).HasMaxLength(16);
            e.Property(x => x.DecidedBy).HasMaxLength(256);
            e.Property(x => x.Reason).HasMaxLength(1024);
            e.HasIndex(x => x.SubmittedAtMs);
        });
        modelBuilder.Entity<ItemFactRecord>(e =>
        {
            e.ToTable("item_facts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(512);
            e.Property(x => x.Version).HasMaxLength(128);
            e.Property(x => x.Tier).HasMaxLength(16);
            e.Property(x => x.Signals).HasMaxLength(1024);
            e.HasIndex(x => x.RequestId);
        });
    }
}
