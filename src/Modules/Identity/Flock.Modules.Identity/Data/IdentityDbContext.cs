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

/// <summary>The Identity data layer. Owns the <c>identity</c> schema and nothing else.</summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public const string Schema = "identity";

    public DbSet<UserRecord> Users => Set<UserRecord>();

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
    }
}
