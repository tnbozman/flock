using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Advisories.Data;

/// <summary>The watch's shared state. Services use this, never the DbContext directly.</summary>
public interface IWatchStateRepository
{
    Task<WatchStateRecord?> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(WatchStateRecord state, CancellationToken cancellationToken);
}

internal sealed class WatchStateRepository(AdvisoriesDbContext db) : IWatchStateRepository
{
    public Task<WatchStateRecord?> GetAsync(CancellationToken cancellationToken) =>
        db.WatchState.AsNoTracking().SingleOrDefaultAsync(w => w.Id == WatchStateRecord.Only, cancellationToken);

    public async Task SaveAsync(WatchStateRecord state, CancellationToken cancellationToken)
    {
        if (await db.WatchState.AnyAsync(w => w.Id == WatchStateRecord.Only, cancellationToken))
        {
            db.WatchState.Update(state);
        }
        else
        {
            db.WatchState.Add(state);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
