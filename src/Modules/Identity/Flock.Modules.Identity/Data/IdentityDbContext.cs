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
}

/// <summary>The Identity data layer. Owns the <c>identity</c> schema and nothing else.</summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public const string Schema = "identity";

    public DbSet<UserRecord> Users => Set<UserRecord>();

    public DbSet<AccessTokenRecord> AccessTokens => Set<AccessTokenRecord>();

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
            e.HasIndex(x => new { x.Provider, x.Subject }).IsUnique();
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
            e.HasIndex(x => x.Hash).IsUnique();
            e.HasIndex(x => new { x.OwnerProvider, x.OwnerSubject });
        });
    }
}
