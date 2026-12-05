using Flock.BuildingBlocks.Data;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Advisories.Data;

/// <summary>
/// A cyber lead's risk assessment (the vet check) of one version: which advisories they accepted,
/// why, and until when. Rows are only ever added; an assessment ends when it runs out.
/// </summary>
public sealed class AssessmentRecord
{
    public Guid Id { get; set; }

    public required string Ecosystem { get; set; }

    public required string Name { get; set; }

    public required string Version { get; set; }

    /// <summary>The advisory ids accepted, separated by spaces.</summary>
    public required string AdvisoryIds { get; set; }

    public required string Rationale { get; set; }

    public required string AssessorId { get; set; }

    public required string AssessorName { get; set; }

    public DateTimeOffset At { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The note whose draft the cyber lead started from, or null.</summary>
    public Guid? DraftNoteId { get; set; }

    /// <summary>Who drafted it, such as "Dana (agent: flock agent)".</summary>
    public string? DraftedBy { get; set; }

    /// <summary>True when recorded exactly as drafted.</summary>
    public bool? AsDrafted { get; set; }

    public IReadOnlyList<string> Advisories => AdvisoryIds.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>
/// How the watch is doing, shared by every replica: one row, written by whichever replica holds the
/// watch's lease, so any replica can say when the flock was last scanned and what was found.
/// </summary>
public sealed class WatchStateRecord
{
    public const int Only = 1;

    public int Id { get; set; } = Only;

    public DateTimeOffset? LastRunAt { get; set; }

    /// <summary>The last successful scan's result, as JSON.</summary>
    public string? LastResult { get; set; }

    public DateTimeOffset? FailingSince { get; set; }

    public string? Failure { get; set; }
}

/// <summary>
/// A notice the watch has raised: a fix found, an advisory found, a risk acceptance about to run out. Kept so each is
/// raised once, however many rounds and replicas see it.
/// </summary>
public sealed class NoticeRecord
{
    /// <summary>The notice's kind, such as <c>fix-available</c>.</summary>
    public required string Kind { get; set; }

    /// <summary>What it's about, such as <c>pkg:npm/lodash@4.17.20 pkg:npm/lodash@4.17.21</c>.</summary>
    public required string Key { get; set; }

    public DateTimeOffset RaisedAt { get; set; }
}

/// <summary>The Advisories module's data layer. Owns the <c>advisories</c> schema and nothing else.</summary>
public sealed class AdvisoriesDbContext(DbContextOptions<AdvisoriesDbContext> options) : DbContext(options)
{
    public const string Schema = "advisories";

    public DbSet<AssessmentRecord> Assessments => Set<AssessmentRecord>();

    public DbSet<WatchStateRecord> WatchState => Set<WatchStateRecord>();

    public DbSet<NoticeRecord> Notices => Set<NoticeRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<AssessmentRecord>(e =>
        {
            e.ToTable("assessments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Ecosystem).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(512);
            e.Property(x => x.Version).HasMaxLength(128);
            e.Property(x => x.AdvisoryIds).HasMaxLength(2000);
            e.Property(x => x.Rationale).HasMaxLength(4000);
            e.Property(x => x.AssessorId).HasMaxLength(330);
            e.Property(x => x.AssessorName).HasMaxLength(256);
            e.Property(x => x.DraftedBy).HasMaxLength(512);
            e.Ignore(x => x.Advisories);
            e.HasIndex(x => new { x.Ecosystem, x.Name, x.Version });
        });
        modelBuilder.Entity<WatchStateRecord>(e =>
        {
            e.ToTable("watch_state");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Failure).HasMaxLength(2000);
        });
        modelBuilder.Entity<NoticeRecord>(e =>
        {
            e.ToTable("notices");
            e.HasKey(x => new { x.Kind, x.Key });
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.Key).HasMaxLength(800);
        });
        modelBuilder.HasJobLeases("watch_leases");
    }
}
