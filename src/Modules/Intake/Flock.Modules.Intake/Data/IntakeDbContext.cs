using Flock.Modules.Intake.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Intake.Data;

/// <summary>A request for a tree of package versions to join the flock.</summary>
public sealed class RequestRecord
{
    public Guid Id { get; set; }

    public required string Ecosystem { get; set; }

    public required string Project { get; set; }

    public required string Justification { get; set; }

    public required string RequestedById { get; set; }

    public required string RequestedByName { get; set; }

    /// <summary>The team the request is for. Its team leads decide it, and its people hear about what happens to it.</summary>
    public Guid? TeamId { get; set; }

    public string? TeamName { get; set; }

    public DateTimeOffset SubmittedAt { get; set; }

    public RequestStatus Status { get; set; }

    public int TotalCount { get; set; }

    public int ToReviewCount { get; set; }

    public int BlockedCount { get; set; }

    /// <summary>Lockfile entries that can't come through flock, one per line.</summary>
    public string Skipped { get; set; } = string.Empty;

    public string? DecidedById { get; set; }

    public string? DecidedByName { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public string? DecisionReason { get; set; }

    /// <summary>The highest tier among the versions to review; null when there are none.</summary>
    public Tier? Tier { get; set; }

    /// <summary>Red versions: a cyber lead has to assess them before the tree can be approved.</summary>
    public int NeedsAssessmentCount { get; set; }

    public List<RequestItemRecord> Items { get; set; } = [];
}

/// <summary>One version in a requested tree, and what intake found.</summary>
public sealed class RequestItemRecord
{
    public Guid Id { get; set; }

    public Guid RequestId { get; set; }

    public required string Name { get; set; }

    public required string Version { get; set; }

    /// <summary>The hash a reviewer approves it at: upstream's, once it matched the lockfile's.</summary>
    public string? Integrity { get; set; }

    /// <summary>For a version of several files (Maven), the file manifest <see cref="Integrity"/> is the sha256 of.</summary>
    public string? Files { get; set; }

    public bool Direct { get; set; }

    public bool Development { get; set; }

    public ItemVerdict Verdict { get; set; }

    public string? Note { get; set; }

    public Tier? Tier { get; set; }

    public Lane? Lane { get; set; }

    /// <summary>The vet check's evidence (<see cref="ItemEvidence"/>) as JSON, for versions waiting for a decision.</summary>
    public string? Evidence { get; set; }
}

/// <summary>Intake's data layer. Owns the <c>intake</c> schema and nothing else.</summary>
public sealed class IntakeDbContext(DbContextOptions<IntakeDbContext> options) : DbContext(options)
{
    public const string Schema = "intake";

    public DbSet<RequestRecord> Requests => Set<RequestRecord>();

    public DbSet<RequestItemRecord> Items => Set<RequestItemRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<RequestRecord>(e =>
        {
            e.ToTable("requests");
            e.HasKey(x => x.Id);
            e.Property(x => x.Ecosystem).HasMaxLength(32);
            e.Property(x => x.Project).HasMaxLength(200);
            e.Property(x => x.Justification).HasMaxLength(2000);
            e.Property(x => x.RequestedById).HasMaxLength(330);
            e.Property(x => x.RequestedByName).HasMaxLength(256);
            e.Property(x => x.TeamName).HasMaxLength(256);
            e.HasIndex(x => x.TeamId);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.DecidedById).HasMaxLength(330);
            e.Property(x => x.DecidedByName).HasMaxLength(256);
            e.Property(x => x.DecisionReason).HasMaxLength(1024);
            e.Property(x => x.Tier).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.Status);
            e.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.RequestId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<RequestItemRecord>(e =>
        {
            e.ToTable("request_items");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(512);
            e.Property(x => x.Version).HasMaxLength(128);
            e.Property(x => x.Integrity).HasMaxLength(256);
            e.Property(x => x.Verdict).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Note).HasMaxLength(1024);
            e.Property(x => x.Tier).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Lane).HasConversion<string>().HasMaxLength(32);
            e.HasIndex(x => new { x.Name, x.Version });
        });
    }
}
