using Flock.Modules.Catalogue.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Catalogue.Data;

/// <summary>Data access for package versions. Services use this, never the DbContext directly.</summary>
public interface IPackageVersionRepository
{
    Task<PackageVersionRecord?> FindAsync(string ecosystem, string name, string version, CancellationToken cancellationToken);

    /// <summary>Approved versions of a package that have a recorded hash.</summary>
    Task<IReadOnlyList<PackageVersionRecord>> ListApprovedAsync(string ecosystem, string name, CancellationToken cancellationToken);
}

internal sealed class PackageVersionRepository(CatalogueDbContext db) : IPackageVersionRepository
{
    public Task<PackageVersionRecord?> FindAsync(string ecosystem, string name, string version, CancellationToken cancellationToken) =>
        db.PackageVersions.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Ecosystem == ecosystem && p.Name == name && p.Version == version, cancellationToken);

    public async Task<IReadOnlyList<PackageVersionRecord>> ListApprovedAsync(string ecosystem, string name, CancellationToken cancellationToken) =>
        await db.PackageVersions.AsNoTracking()
            .Where(p => p.Ecosystem == ecosystem && p.Name == name && p.State == PackageState.Approved && p.Integrity != null)
            .ToListAsync(cancellationToken);
}
