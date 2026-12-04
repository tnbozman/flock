using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Assurance.Data;

/// <summary>Releases and their components, patch-window clocks, and each application's last exposure.</summary>
public interface IProductRepository
{
    /// <summary>
    /// Records a release, replacing one of the same version in the same environment, and drops all but the
    /// newest <paramref name="keep"/> releases of that environment.
    /// </summary>
    Task AddReleaseAsync(ReleaseRecord release, IReadOnlyList<ReleaseComponentRecord> components, int keep, CancellationToken cancellationToken);

    /// <summary>An application's releases, newest first.</summary>
    Task<IReadOnlyList<ReleaseRecord>> ReleasesAsync(string groupKey, CancellationToken cancellationToken);

    Task<IReadOnlyList<ReleaseComponentRecord>> ComponentsAsync(IReadOnlyCollection<Guid> releaseIds, CancellationToken cancellationToken);

    /// <summary>The clocks that exist for these keys.</summary>
    Task<IReadOnlyDictionary<string, long>> ClocksAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken);

    /// <summary>Starts clocks that don't exist yet. A clock that another replica started first keeps its time.</summary>
    Task StartClocksAsync(IReadOnlyCollection<string> keys, long nowMs, CancellationToken cancellationToken);

    Task<ExposureRecord?> ExposureAsync(string groupKey, CancellationToken cancellationToken);

    Task SaveExposureAsync(string groupKey, string digest, long nowMs, CancellationToken cancellationToken);

    /// <summary>Removes the releases and exposure of groups that no longer exist.</summary>
    Task<int> ForgetAsync(IReadOnlyCollection<string> existingKeys, CancellationToken cancellationToken);
}

internal sealed class ProductRepository(AssuranceDbContext db) : IProductRepository
{
    public async Task AddReleaseAsync(ReleaseRecord release, IReadOnlyList<ReleaseComponentRecord> components, int keep, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var same = await db.Releases.Where(r => r.GroupKey == release.GroupKey && r.Environment == release.Environment)
            .OrderByDescending(r => r.RecordedAtMs).Select(r => new { r.Id, r.Version }).ToListAsync(cancellationToken);
        var drop = same.Where(r => r.Version == release.Version).Select(r => r.Id)
            .Concat(same.Where(r => r.Version != release.Version).Skip(keep - 1).Select(r => r.Id))
            .ToList();
        if (drop.Count > 0)
        {
            await db.ReleaseComponents.Where(c => drop.Contains(c.ReleaseId)).ExecuteDeleteAsync(cancellationToken);
            await db.Releases.Where(r => drop.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        db.Releases.Add(release);
        db.ReleaseComponents.AddRange(components);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
    }

    public async Task<IReadOnlyList<ReleaseRecord>> ReleasesAsync(string groupKey, CancellationToken cancellationToken) =>
        (await db.Releases.AsNoTracking().Where(r => r.GroupKey == groupKey).ToListAsync(cancellationToken))
            .OrderByDescending(r => r.RecordedAtMs).ToList();

    public async Task<IReadOnlyList<ReleaseComponentRecord>> ComponentsAsync(IReadOnlyCollection<Guid> releaseIds, CancellationToken cancellationToken)
    {
        var ids = releaseIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await db.ReleaseComponents.AsNoTracking().Where(c => ids.Contains(c.ReleaseId)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, long>> ClocksAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var chunk in keys.Distinct(StringComparer.Ordinal).Chunk(500))
        {
            foreach (var clock in await db.FixClocks.AsNoTracking().Where(c => chunk.Contains(c.Key)).ToListAsync(cancellationToken))
            {
                found[clock.Key] = clock.SinceMs;
            }
        }

        return found;
    }

    public async Task StartClocksAsync(IReadOnlyCollection<string> keys, long nowMs, CancellationToken cancellationToken)
    {
        foreach (var key in keys.Distinct(StringComparer.Ordinal))
        {
            db.FixClocks.Add(new FixClockRecord { Key = key, SinceMs = nowMs });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Another replica started it first; its time stands.
            }

            db.ChangeTracker.Clear();
        }
    }

    public Task<ExposureRecord?> ExposureAsync(string groupKey, CancellationToken cancellationToken) =>
        db.Exposures.AsNoTracking().SingleOrDefaultAsync(e => e.GroupKey == groupKey, cancellationToken);

    public async Task SaveExposureAsync(string groupKey, string digest, long nowMs, CancellationToken cancellationToken)
    {
        var existing = await db.Exposures.SingleOrDefaultAsync(e => e.GroupKey == groupKey, cancellationToken);
        if (existing is null)
        {
            db.Exposures.Add(new ExposureRecord { GroupKey = groupKey, Digest = digest, ChangedAtMs = nowMs });
        }
        else
        {
            existing.Digest = digest;
            existing.ChangedAtMs = nowMs;
        }

        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
    }

    public async Task<int> ForgetAsync(IReadOnlyCollection<string> existingKeys, CancellationToken cancellationToken)
    {
        var keys = existingKeys.ToList();
        var gone = await db.Releases.Where(r => !keys.Contains(r.GroupKey)).Select(r => r.Id).ToListAsync(cancellationToken);
        var removed = 0;
        if (gone.Count > 0)
        {
            await db.ReleaseComponents.Where(c => gone.Contains(c.ReleaseId)).ExecuteDeleteAsync(cancellationToken);
            removed += await db.Releases.Where(r => gone.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        return removed + await db.Exposures.Where(e => !keys.Contains(e.GroupKey)).ExecuteDeleteAsync(cancellationToken);
    }
}
