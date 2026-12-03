using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Review.Data;

/// <summary>A reviewer's decision on one request. Rows are only ever added.</summary>
public sealed class DecisionRecord
{
    public Guid Id { get; set; }

    public Guid RequestId { get; set; }

    public required string Outcome { get; set; }

    public required string ReviewerId { get; set; }

    public required string ReviewerName { get; set; }

    public required string Reason { get; set; }

    public string? Alternative { get; set; }

    /// <summary>How many versions changed state in the fold.</summary>
    public int ChangedCount { get; set; }

    public DateTimeOffset At { get; set; }
}

/// <summary>Review's data layer. Owns the <c>review</c> schema and nothing else.</summary>
/// <summary>A review policy setting an admin changed in flock, overriding the configured default.</summary>
public sealed class ReviewSettingRecord
{
    public required string Key { get; set; }

    public required string Value { get; set; }

    public required string UpdatedById { get; set; }

    public required string UpdatedByName { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ReviewDbContext(DbContextOptions<ReviewDbContext> options) : DbContext(options)
{
    public const string Schema = "review";

    public DbSet<DecisionRecord> Decisions => Set<DecisionRecord>();

    public DbSet<ReviewSettingRecord> Settings => Set<ReviewSettingRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<ReviewSettingRecord>(e =>
        {
            e.ToTable("settings");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Value).HasMaxLength(256);
            e.Property(x => x.UpdatedById).HasMaxLength(330);
            e.Property(x => x.UpdatedByName).HasMaxLength(256);
        });
        modelBuilder.Entity<DecisionRecord>(e =>
        {
            e.ToTable("decisions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Outcome).HasMaxLength(32);
            e.Property(x => x.ReviewerId).HasMaxLength(330);
            e.Property(x => x.ReviewerName).HasMaxLength(256);
            e.Property(x => x.Reason).HasMaxLength(1024);
            e.Property(x => x.Alternative).HasMaxLength(640);
            e.HasIndex(x => x.RequestId);
        });
    }
}
