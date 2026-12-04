using Flock.Modules.Catalogue.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Catalogue.Data;

/// <summary>Data access for package versions and their history. Services use this, never the DbContext directly.</summary>
public interface IPackageVersionRepository
{
    Task<PackageVersionRecord?> FindAsync(string ecosystem, string name, string version, CancellationToken cancellationToken);

    /// <summary>Approved versions of a package that have a recorded hash.</summary>
    Task<IReadOnlyList<PackageVersionRecord>> ListApprovedAsync(string ecosystem, string name, CancellationToken cancellationToken);

    /// <summary>Every approved version with a recorded hash, optionally of one ecosystem.</summary>
    Task<IReadOnlyList<PackageVersionRecord>> ListAllApprovedAsync(string? ecosystem, CancellationToken cancellationToken);

    /// <summary>Every version recorded as quarantined or approved: the two a quarantine can be read from.</summary>
    Task<IReadOnlyList<PackageVersionRecord>> ListQuarantinedOrApprovedAsync(CancellationToken cancellationToken);

    /// <summary>Every version flock knows of one package.</summary>
    Task<IReadOnlyList<PackageVersionRecord>> ListVersionsAsync(string ecosystem, string name, CancellationToken cancellationToken);

    /// <summary>The records for these versions of one ecosystem's packages; versions flock doesn't know are left out.</summary>
    Task<IReadOnlyList<PackageVersionRecord>> FindManyAsync(string ecosystem, IReadOnlyCollection<string> names, CancellationToken cancellationToken);

    /// <summary>Versions matching a name search and state, ordered by name, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<PackageVersionRecord>> SearchAsync(string? ecosystem, string? text, PackageState? state, int take, CancellationToken cancellationToken);

    /// <summary>The audit log of one package, newest first.</summary>
    Task<IReadOnlyList<VersionHistoryRecord>> ListHistoryAsync(string ecosystem, string name, CancellationToken cancellationToken);

    /// <summary>The names of every package flock has a record of, by ecosystem.</summary>
    Task<IReadOnlyList<(string Ecosystem, string Name)>> ListPackagesAsync(CancellationToken cancellationToken);

    /// <summary>Saves new and changed versions and their history rows together, in one transaction.</summary>
    Task SaveDecisionAsync(IReadOnlyList<PackageVersionRecord> added, IReadOnlyList<VersionHistoryRecord> history, CancellationToken cancellationToken);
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

    public async Task<IReadOnlyList<PackageVersionRecord>> ListAllApprovedAsync(string? ecosystem, CancellationToken cancellationToken) =>
        await db.PackageVersions.AsNoTracking()
            .Where(p => (ecosystem == null || p.Ecosystem == ecosystem) && p.State == PackageState.Approved && p.Integrity != null)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PackageVersionRecord>> ListQuarantinedOrApprovedAsync(CancellationToken cancellationToken) =>
        await db.PackageVersions.AsNoTracking()
            .Where(p => p.State == PackageState.Quarantined || p.State == PackageState.Approved)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PackageVersionRecord>> ListVersionsAsync(string ecosystem, string name, CancellationToken cancellationToken) =>
        await db.PackageVersions.AsNoTracking()
            .Where(p => p.Ecosystem == ecosystem && p.Name == name)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PackageVersionRecord>> FindManyAsync(string ecosystem, IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        var found = new List<PackageVersionRecord>();

        // Tracked: a decision changes these records in place.
        foreach (var chunk in names.Distinct(StringComparer.Ordinal).Chunk(200))
        {
            found.AddRange(await db.PackageVersions
                .Where(p => p.Ecosystem == ecosystem && chunk.Contains(p.Name))
                .ToListAsync(cancellationToken));
        }

        return found;
    }

    public async Task<IReadOnlyList<PackageVersionRecord>> SearchAsync(string? ecosystem, string? text, PackageState? state, int take, CancellationToken cancellationToken)
    {
        var query = db.PackageVersions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(ecosystem))
        {
            query = query.Where(p => p.Ecosystem == ecosystem);
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            var lowered = text.Trim().ToLowerInvariant();
            // Translated to SQL LOWER(...) LIKE, the same on every provider; culture doesn't apply.
#pragma warning disable CA1304, CA1311, CA1862
            query = query.Where(p => p.Name.ToLower().Contains(lowered));
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (state is PackageState.Quarantined)
        {
            // An approval whose risk assessment ran out counts as quarantined; the service decides which have.
            query = query.Where(p => p.State == PackageState.Quarantined || (p.State == PackageState.Approved && p.RiskAcceptedUntil != null));
        }
        else if (state is { } wanted)
        {
            query = query.Where(p => p.State == wanted);
        }

        return await query.OrderBy(p => p.Ecosystem).ThenBy(p => p.Name).ThenBy(p => p.Version).Take(take).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<VersionHistoryRecord>> ListHistoryAsync(string ecosystem, string name, CancellationToken cancellationToken) =>
        (await db.History.AsNoTracking()
            .Where(h => h.Ecosystem == ecosystem && h.Name == name)
            .ToListAsync(cancellationToken))
        .OrderByDescending(h => h.At)
        .ToList();

    public async Task<IReadOnlyList<(string Ecosystem, string Name)>> ListPackagesAsync(CancellationToken cancellationToken) =>
        (await db.PackageVersions.AsNoTracking()
            .Select(p => new { p.Ecosystem, p.Name })
            .Distinct()
            .ToListAsync(cancellationToken))
        .Select(p => (p.Ecosystem, p.Name))
        .ToList();

    public async Task SaveDecisionAsync(IReadOnlyList<PackageVersionRecord> added, IReadOnlyList<VersionHistoryRecord> history, CancellationToken cancellationToken)
    {
        db.PackageVersions.AddRange(added);
        db.History.AddRange(history);

        // One SaveChanges is one transaction: the versions and their audit rows commit together.
        await db.SaveChangesAsync(cancellationToken);
    }
}
