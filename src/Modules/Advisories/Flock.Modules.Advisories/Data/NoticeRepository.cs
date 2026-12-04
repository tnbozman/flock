using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Advisories.Data;

/// <summary>Remembers which notices were raised. Services use this, never the DbContext directly.</summary>
public interface INoticeRepository
{
    /// <summary>
    /// Records the notice. True the first time; false when it was already raised (by this replica or another), so
    /// the caller raises it once.
    /// </summary>
    Task<bool> TryRecordAsync(string kind, string key, DateTimeOffset at, CancellationToken cancellationToken);
}

internal sealed class NoticeRepository(AdvisoriesDbContext db) : INoticeRepository
{
    public async Task<bool> TryRecordAsync(string kind, string key, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (await db.Notices.AsNoTracking().AnyAsync(n => n.Kind == kind && n.Key == key, cancellationToken))
        {
            return false;
        }

        var notice = new NoticeRecord { Kind = kind, Key = key, RaisedAt = at };
        db.Notices.Add(notice);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // Another replica raised it first.
            db.Entry(notice).State = EntityState.Detached;
            return false;
        }
    }
}
