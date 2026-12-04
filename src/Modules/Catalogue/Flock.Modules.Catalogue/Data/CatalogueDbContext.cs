using Flock.BuildingBlocks.Data;
using Flock.Modules.Catalogue.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Catalogue.Data;

/// <summary>One package version known to the Catalogue.</summary>
public sealed class PackageVersionRecord
{
    public Guid Id { get; set; }

    public required string Ecosystem { get; set; }

    public required string Name { get; set; }

    public required string Version { get; set; }

    public PackageState State { get; set; }

    public string? Reason { get; set; }

    /// <summary>The hash recorded at approval, in Subresource Integrity form. Downloads must match it.</summary>
    public string? Integrity { get; set; }

    /// <summary>
    /// For a version approved file by file (Maven), the manifest of each file's hashes. <see cref="Integrity"/> is its
    /// sha256, so the gate refuses a manifest that has been changed.
    /// </summary>
    public string? Files { get; set; }

    /// <summary>What to use instead, as a package URL, when a reviewer rejected this version.</summary>
    public string? Alternative { get; set; }

    /// <summary>What upstream says when it deprecates this version, as the last head count found; null when it doesn't.</summary>
    public string? Deprecated { get; set; }

    /// <summary>The stable id of the person who last decided this version's state.</summary>
    public string? DecidedById { get; set; }

    public string? DecidedByName { get; set; }

    /// <summary>The request the decision was made on, if any.</summary>
    public Guid? RequestId { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When the risk assessment that lets this version in runs out. Null when none was needed.</summary>
    public DateTimeOffset? RiskAcceptedUntil { get; set; }

    /// <summary>
    /// The state the flock enforces at <paramref name="now"/>: an approval resting on a risk
    /// assessment that has run out counts as quarantined, so the gate stops serving it on the day.
    /// </summary>
    public PackageState StateAt(DateTimeOffset now) =>
        State == PackageState.Approved && RiskAcceptedUntil is { } until && until <= now ? PackageState.Quarantined : State;

    /// <summary>The reason that goes with <see cref="StateAt"/>.</summary>
    public string? ReasonAt(DateTimeOffset now) =>
        StateAt(now) != State
            ? $"The risk assessment that let it in ran out on {RiskAcceptedUntil:yyyy-MM-dd}. A cyber lead needs to assess it again."
            : Reason;
}

/// <summary>
/// The audit log: every change to a version's state, who made it, why, and on which request.
/// Rows are only ever added.
/// </summary>
public sealed class VersionHistoryRecord
{
    public Guid Id { get; set; }

    public required string Ecosystem { get; set; }

    public required string Name { get; set; }

    public required string Version { get; set; }

    public PackageState FromState { get; set; }

    public PackageState ToState { get; set; }

    public string? Integrity { get; set; }

    public required string Reason { get; set; }

    public string? Alternative { get; set; }

    public required string ActorId { get; set; }

    public required string ActorName { get; set; }

    public Guid? RequestId { get; set; }

    public DateTimeOffset At { get; set; }
}

/// <summary>
/// The last result of a scheduled job, for a module that keeps no data of its own (the Gateway's
/// head count), so every replica reports the same one.
/// </summary>
public sealed class JobResultRecord
{
    public required string Job { get; set; }

    /// <summary>The result as the owning module wrote it (JSON). The Catalogue doesn't read it.</summary>
    public required string Result { get; set; }

    public DateTimeOffset SavedAt { get; set; }
}

/// <summary>The Catalogue's data layer. Owns the <c>catalogue</c> schema and nothing else.</summary>
public sealed class CatalogueDbContext(DbContextOptions<CatalogueDbContext> options) : DbContext(options)
{
    public const string Schema = "catalogue";

    public DbSet<PackageVersionRecord> PackageVersions => Set<PackageVersionRecord>();

    public DbSet<VersionHistoryRecord> History => Set<VersionHistoryRecord>();

    public DbSet<JobResultRecord> JobResults => Set<JobResultRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<PackageVersionRecord>(e =>
        {
            e.ToTable("package_versions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Ecosystem).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(512);
            e.Property(x => x.Version).HasMaxLength(128);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Deprecated).HasMaxLength(1024);
            e.Property(x => x.Reason).HasMaxLength(1024);
            e.Property(x => x.Integrity).HasMaxLength(256);
            e.Property(x => x.Alternative).HasMaxLength(640);
            e.Property(x => x.DecidedById).HasMaxLength(330);
            e.Property(x => x.DecidedByName).HasMaxLength(256);
            e.HasIndex(x => new { x.Ecosystem, x.Name, x.Version }).IsUnique();
        });
        modelBuilder.Entity<VersionHistoryRecord>(e =>
        {
            e.ToTable("version_history");
            e.HasKey(x => x.Id);
            e.Property(x => x.Ecosystem).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(512);
            e.Property(x => x.Version).HasMaxLength(128);
            e.Property(x => x.FromState).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.ToState).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Integrity).HasMaxLength(256);
            e.Property(x => x.Reason).HasMaxLength(1024);
            e.Property(x => x.Alternative).HasMaxLength(640);
            e.Property(x => x.ActorId).HasMaxLength(330);
            e.Property(x => x.ActorName).HasMaxLength(256);
            e.HasIndex(x => new { x.Ecosystem, x.Name });
            e.HasIndex(x => x.RequestId);
        });
        modelBuilder.Entity<JobResultRecord>(e =>
        {
            e.ToTable("job_results");
            e.HasKey(x => x.Job);
            e.Property(x => x.Job).HasMaxLength(100);
        });
        modelBuilder.HasJobLeases("job_leases");
    }
}
