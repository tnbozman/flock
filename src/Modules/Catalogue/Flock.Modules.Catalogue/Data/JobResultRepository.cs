using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Catalogue.Data;

/// <summary>The last result of each scheduled job a schema-less module runs.</summary>
public interface IJobResultRepository
{
    Task SaveAsync(string job, string result, CancellationToken cancellationToken);

    Task<string?> FindAsync(string job, CancellationToken cancellationToken);
}

internal sealed class JobResultRepository(CatalogueDbContext db, TimeProvider clock) : IJobResultRepository
{
    public async Task SaveAsync(string job, string result, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var updated = await db.JobResults.Where(r => r.Job == job)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Result, result).SetProperty(r => r.SavedAt, now), cancellationToken);
        if (updated > 0)
        {
            return;
        }

        var record = new JobResultRecord { Job = job, Result = result, SavedAt = now };
        db.JobResults.Add(record);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another replica saved one first; this one is newer.
            db.Entry(record).State = EntityState.Detached;
            await db.JobResults.Where(r => r.Job == job)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Result, result).SetProperty(r => r.SavedAt, now), cancellationToken);
        }
    }

    public Task<string?> FindAsync(string job, CancellationToken cancellationToken) =>
        db.JobResults.AsNoTracking().Where(r => r.Job == job).Select(r => r.Result).FirstOrDefaultAsync(cancellationToken);
}
