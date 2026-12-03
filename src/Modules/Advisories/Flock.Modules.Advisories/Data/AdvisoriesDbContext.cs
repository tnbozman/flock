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

    public IReadOnlyList<string> Advisories => AdvisoryIds.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>The Advisories module's data layer. Owns the <c>advisories</c> schema and nothing else.</summary>
public sealed class AdvisoriesDbContext(DbContextOptions<AdvisoriesDbContext> options) : DbContext(options)
{
    public const string Schema = "advisories";

    public DbSet<AssessmentRecord> Assessments => Set<AssessmentRecord>();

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
            e.Ignore(x => x.Advisories);
            e.HasIndex(x => new { x.Ecosystem, x.Name, x.Version });
        });
    }
}
