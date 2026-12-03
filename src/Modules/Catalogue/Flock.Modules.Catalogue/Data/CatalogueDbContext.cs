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

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>The Catalogue's data layer. Owns the <c>catalogue</c> schema and nothing else.</summary>
public sealed class CatalogueDbContext(DbContextOptions<CatalogueDbContext> options) : DbContext(options)
{
    public const string Schema = "catalogue";

    public DbSet<PackageVersionRecord> PackageVersions => Set<PackageVersionRecord>();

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
            e.Property(x => x.Reason).HasMaxLength(1024);
            e.Property(x => x.Integrity).HasMaxLength(256);
            e.HasIndex(x => new { x.Ecosystem, x.Name, x.Version }).IsUnique();
        });
    }
}
