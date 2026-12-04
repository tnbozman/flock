using Flock.BuildingBlocks.Data;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Assurance.Data;

/// <summary>
/// A group: an application (projects that ship as one product) or a portfolio (applications and other
/// portfolios). The key is what a GRC platform knows it by, such as an asset's <c>ref_id</c>.
/// </summary>
public sealed class GroupRecord
{
    public required string Key { get; set; }

    public required string Name { get; set; }

    /// <summary><c>Application</c> or <c>Portfolio</c>.</summary>
    public required string Kind { get; set; }

    /// <summary>The portfolio this group sits in, if any.</summary>
    public string? ParentKey { get; set; }

    public Guid? OwnerTeamId { get; set; }

    /// <summary>The owning team's name when it was set, for display.</summary>
    public string? OwnerTeamName { get; set; }

    /// <summary><c>low</c>, <c>medium</c>, <c>high</c> or <c>critical</c>.</summary>
    public required string Criticality { get; set; }

    public bool InternetFacing { get; set; }

    /// <summary>Where it deploys, such as <c>production staging</c>, separated by spaces.</summary>
    public required string Environments { get; set; }

    public required string UpdatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A lockfile project or a repository that belongs to an application.</summary>
public sealed class GroupMemberRecord
{
    public required string GroupKey { get; set; }

    /// <summary><c>project</c> (as named on requests) or <c>repository</c> (such as <c>github.com/acme/payments-api</c>).</summary>
    public required string Kind { get; set; }

    public required string Value { get; set; }
}

/// <summary>
/// Something that happened, kept as the input to a day's checks. Recorded once per event (the outbox can
/// deliver twice), and only the facts a check needs: no package contents, nothing from other schemas.
/// </summary>
public sealed class EvidenceFactRecord
{
    /// <summary>The CloudEvents <c>id</c>, or a generated id for facts flock observes itself.</summary>
    public required string Id { get; set; }

    /// <summary>What kind of fact, such as <c>integrity-mismatch</c> (see <c>FactKinds</c>).</summary>
    public required string Kind { get; set; }

    public required string Subject { get; set; }

    /// <summary>The person or part of flock that caused it. Never published: evidence counts, it doesn't name.</summary>
    public required string Actor { get; set; }

    /// <summary>The lockfile projects it concerns, one per line, for evidence scoped to a group or project.</summary>
    public required string Projects { get; set; }

    /// <summary>The few values a check needs, as JSON.</summary>
    public required string Data { get; set; }

    public long OccurredAtMs { get; set; }
}

/// <summary>A review policy a cyber lead approved as the risk profile. The latest one is in force.</summary>
public sealed class RiskProfileRecord
{
    public Guid Id { get; set; }

    public required string Sha256 { get; set; }

    /// <summary>The policy document approved, as canonical JSON.</summary>
    public required string Document { get; set; }

    public required string ApprovedById { get; set; }

    public required string ApprovedByName { get; set; }

    public long ApprovedAtMs { get; set; }
}

/// <summary>A sealed UTC day. Never changed once written: re-reading it returns the same bytes.</summary>
public sealed class SealedDayRecord
{
    /// <summary><c>yyyy-MM-dd</c>.</summary>
    public required string Date { get; set; }

    /// <summary>The in-toto statement, exactly the bytes that were signed.</summary>
    public required string Statement { get; set; }

    /// <summary>The DSSE envelope, as JSON.</summary>
    public required string Envelope { get; set; }

    /// <summary>SHA-256 of <see cref="Statement"/>, lower-case hex.</summary>
    public required string Sha256 { get; set; }

    public string? PreviousSha256 { get; set; }

    public required string KeyId { get; set; }

    public int Passed { get; set; }

    public int Failed { get; set; }

    /// <summary>Some check's outcome differs from the day before.</summary>
    public bool Changed { get; set; }

    public long SealedAtMs { get; set; }
}

/// <summary>
/// A release of an application, recorded from its SBOM. flock keeps the current and the previous release per
/// environment, never the SBOM itself: only its components' package URLs.
/// </summary>
public sealed class ReleaseRecord
{
    public Guid Id { get; set; }

    public required string GroupKey { get; set; }

    /// <summary>Where it's deployed, such as <c>production</c>.</summary>
    public required string Environment { get; set; }

    public required string Version { get; set; }

    /// <summary>SHA-256 of the SBOM as sent, so a collector can match it to the file it holds.</summary>
    public required string Sha256 { get; set; }

    /// <summary>Components with a package URL.</summary>
    public int Components { get; set; }

    /// <summary>Components the SBOM lists without a package URL, which flock can't check.</summary>
    public int Unidentified { get; set; }

    /// <summary>The CI repository or person that sent it.</summary>
    public required string RecordedBy { get; set; }

    public long RecordedAtMs { get; set; }
}

/// <summary>One component of a release: a package version, by package URL. Never its contents.</summary>
public sealed class ReleaseComponentRecord
{
    public Guid ReleaseId { get; set; }

    /// <summary>The package URL without qualifiers, such as <c>pkg:npm/%40types/node@22.1.0</c>.</summary>
    public required string Purl { get; set; }

    /// <summary>The package URL type, which is flock's ecosystem name where flock governs it.</summary>
    public required string Type { get; set; }

    /// <summary>The name as the ecosystem writes it, with any namespace.</summary>
    public required string Name { get; set; }

    public required string Version { get; set; }
}

/// <summary>
/// When flock first saw a fix (or a malware report) listed for an advisory on a package: the start of the patch
/// window for every application that ships an affected version.
/// </summary>
public sealed class FixClockRecord
{
    /// <summary><c>&lt;type&gt;/&lt;name&gt;#&lt;advisory id&gt;</c>.</summary>
    public required string Key { get; set; }

    public long SinceMs { get; set; }
}

/// <summary>An application's exposure when it last changed: enough to tell what changed next time. No history is kept.</summary>
public sealed class ExposureRecord
{
    public required string GroupKey { get; set; }

    /// <summary>Each finding as <c>purl advisory state</c>, and each check as <c>id outcome</c>, one per line, sorted.</summary>
    public required string Digest { get; set; }

    public long ChangedAtMs { get; set; }
}

/// <summary>The Assurance module's data layer. Owns the <c>assurance</c> schema and nothing else.</summary>
public sealed class AssuranceDbContext(DbContextOptions<AssuranceDbContext> options) : DbContext(options)
{
    public const string Schema = "assurance";

    public DbSet<GroupRecord> Groups => Set<GroupRecord>();

    public DbSet<GroupMemberRecord> Members => Set<GroupMemberRecord>();

    public DbSet<EvidenceFactRecord> Facts => Set<EvidenceFactRecord>();

    public DbSet<RiskProfileRecord> RiskProfiles => Set<RiskProfileRecord>();

    public DbSet<SealedDayRecord> Days => Set<SealedDayRecord>();

    public DbSet<ReleaseRecord> Releases => Set<ReleaseRecord>();

    public DbSet<ReleaseComponentRecord> ReleaseComponents => Set<ReleaseComponentRecord>();

    public DbSet<FixClockRecord> FixClocks => Set<FixClockRecord>();

    public DbSet<ExposureRecord> Exposures => Set<ExposureRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<GroupRecord>(e =>
        {
            e.ToTable("groups");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.ParentKey).HasMaxLength(64);
            e.Property(x => x.OwnerTeamName).HasMaxLength(256);
            e.Property(x => x.Criticality).HasMaxLength(16);
            e.Property(x => x.Environments).HasMaxLength(512);
            e.Property(x => x.UpdatedBy).HasMaxLength(256);
            e.HasIndex(x => x.ParentKey);
        });
        modelBuilder.Entity<GroupMemberRecord>(e =>
        {
            e.ToTable("group_members");
            e.HasKey(x => new { x.GroupKey, x.Kind, x.Value });
            e.Property(x => x.GroupKey).HasMaxLength(64);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.Value).HasMaxLength(200);
            e.HasIndex(x => new { x.Kind, x.Value });
        });
        modelBuilder.Entity<EvidenceFactRecord>(e =>
        {
            e.ToTable("facts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Kind).HasMaxLength(64);
            e.Property(x => x.Subject).HasMaxLength(640);
            e.Property(x => x.Actor).HasMaxLength(256);
            e.Property(x => x.Projects).HasMaxLength(4000);
            e.Property(x => x.Data).HasMaxLength(4000);
            e.HasIndex(x => x.OccurredAtMs);
            e.HasIndex(x => new { x.Kind, x.OccurredAtMs });
            e.HasIndex(x => new { x.Kind, x.Subject });
        });
        modelBuilder.Entity<RiskProfileRecord>(e =>
        {
            e.ToTable("risk_profiles");
            e.HasKey(x => x.Id);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Document).HasMaxLength(4000);
            e.Property(x => x.ApprovedById).HasMaxLength(330);
            e.Property(x => x.ApprovedByName).HasMaxLength(256);
            e.HasIndex(x => x.ApprovedAtMs);
        });
        modelBuilder.Entity<SealedDayRecord>(e =>
        {
            e.ToTable("sealed_days");
            e.HasKey(x => x.Date);
            e.Property(x => x.Date).HasMaxLength(10);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.PreviousSha256).HasMaxLength(64);
            e.Property(x => x.KeyId).HasMaxLength(64);
        });
        modelBuilder.Entity<ReleaseRecord>(e =>
        {
            e.ToTable("releases");
            e.HasKey(x => x.Id);
            e.Property(x => x.GroupKey).HasMaxLength(64);
            e.Property(x => x.Environment).HasMaxLength(64);
            e.Property(x => x.Version).HasMaxLength(128);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.RecordedBy).HasMaxLength(256);
            e.HasIndex(x => new { x.GroupKey, x.Environment, x.RecordedAtMs });
        });
        modelBuilder.Entity<ReleaseComponentRecord>(e =>
        {
            e.ToTable("release_components");
            e.HasKey(x => new { x.ReleaseId, x.Purl });
            e.Property(x => x.Purl).HasMaxLength(640);
            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(400);
            e.Property(x => x.Version).HasMaxLength(200);
        });
        modelBuilder.Entity<FixClockRecord>(e =>
        {
            e.ToTable("fix_clocks");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(640);
        });
        modelBuilder.Entity<ExposureRecord>(e =>
        {
            e.ToTable("exposures");
            e.HasKey(x => x.GroupKey);
            e.Property(x => x.GroupKey).HasMaxLength(64);
        });
        modelBuilder.HasJobLeases("assurance_leases");
    }
}
