using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Identity.Data;

/// <summary>A person who has signed in. Roles aren't stored: they come from the identity provider every time.</summary>
public sealed class UserRecord
{
    public Guid Id { get; set; }

    public required string Provider { get; set; }

    public required string Subject { get; set; }

    public string? Email { get; set; }

    public required string DisplayName { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>The name the identity provider provisioned the person under (SCIM <c>userName</c>), such as a UPN.</summary>
    public string? UserName { get; set; }

    /// <summary>False once provisioning deactivated the person: they keep no roles, teams or tokens in flock.</summary>
    public bool Active { get; set; } = true;

    /// <summary>When SCIM provisioning took the person on. Null for people who only ever signed in.</summary>
    public DateTimeOffset? ProvisionedAt { get; set; }
}

/// <summary>A team, provisioned from an identity provider group.</summary>
public sealed class TeamRecord
{
    public Guid Id { get; set; }

    public required string DisplayName { get; set; }

    /// <summary>The group's id in the identity provider (Entra ID's object id).</summary>
    public string? ExternalId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A person in a team.</summary>
public sealed class TeamMemberRecord
{
    public Guid TeamId { get; set; }

    public Guid UserId { get; set; }
}

/// <summary>
/// A token a SCIM client (Entra ID provisioning) uses to provision people and teams. Only its SHA-256
/// hash is stored. It can do nothing but provision.
/// </summary>
public sealed class ProvisioningTokenRecord
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public required string Prefix { get; set; }

    public required string Hash { get; set; }

    public required string CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>
/// A personal access token for package managers. Only its SHA-256 hash is stored; the token itself
/// is shown once, when it is created.
/// </summary>
public sealed class AccessTokenRecord
{
    public Guid Id { get; set; }

    public required string OwnerProvider { get; set; }

    public required string OwnerSubject { get; set; }

    public required string OwnerName { get; set; }

    public required string Name { get; set; }

    /// <summary>The first characters of the token, so a person can tell their tokens apart.</summary>
    public required string Prefix { get; set; }

    /// <summary>Lower-case hex SHA-256 of the whole token.</summary>
    public required string Hash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>Set for a team's token (for CI): it belongs to the team, not to the person who made it.</summary>
    public Guid? TeamId { get; set; }

    /// <summary>True for an agent token: it signs in with no role, only its <see cref="Scopes"/>, and never decides.</summary>
    public bool Agent { get; set; }

    /// <summary>An agent token's scopes, separated by spaces, such as <c>read request note</c>.</summary>
    public string? Scopes { get; set; }
}

/// <summary>The Identity data layer. Owns the <c>identity</c> schema and nothing else.</summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public const string Schema = "identity";

    public DbSet<UserRecord> Users => Set<UserRecord>();

    public DbSet<AccessTokenRecord> AccessTokens => Set<AccessTokenRecord>();

    public DbSet<TeamRecord> Teams => Set<TeamRecord>();

    public DbSet<TeamMemberRecord> TeamMembers => Set<TeamMemberRecord>();

    public DbSet<ProvisioningTokenRecord> ProvisioningTokens => Set<ProvisioningTokenRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<UserRecord>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Provider).HasMaxLength(64);
            e.Property(x => x.Subject).HasMaxLength(256);
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.DisplayName).HasMaxLength(256);
            e.Property(x => x.UserName).HasMaxLength(256);
            e.HasIndex(x => new { x.Provider, x.Subject }).IsUnique();
            e.HasIndex(x => x.UserName);
        });
        modelBuilder.Entity<AccessTokenRecord>(e =>
        {
            e.ToTable("access_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerProvider).HasMaxLength(64);
            e.Property(x => x.OwnerSubject).HasMaxLength(256);
            e.Property(x => x.OwnerName).HasMaxLength(256);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Prefix).HasMaxLength(16);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Property(x => x.Scopes).HasMaxLength(64);
            e.HasIndex(x => x.Hash).IsUnique();
            e.HasIndex(x => new { x.OwnerProvider, x.OwnerSubject });
            e.HasIndex(x => x.TeamId);
        });
        modelBuilder.Entity<TeamRecord>(e =>
        {
            e.ToTable("teams");
            e.HasKey(x => x.Id);
            e.Property(x => x.DisplayName).HasMaxLength(256);
            e.Property(x => x.ExternalId).HasMaxLength(256);
            e.HasIndex(x => x.DisplayName);
            e.HasIndex(x => x.ExternalId);
        });
        modelBuilder.Entity<TeamMemberRecord>(e =>
        {
            e.ToTable("team_members");
            e.HasKey(x => new { x.TeamId, x.UserId });
            e.HasIndex(x => x.UserId);
            e.HasOne<TeamRecord>().WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UserRecord>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ProvisioningTokenRecord>(e =>
        {
            e.ToTable("provisioning_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Prefix).HasMaxLength(16);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Property(x => x.CreatedBy).HasMaxLength(256);
            e.HasIndex(x => x.Hash).IsUnique();
        });
    }
}
