using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Review.Data;

/// <summary>Data access for review settings. Services use this, never the DbContext directly.</summary>
public interface IReviewSettingsRepository
{
    Task<ReviewSettingRecord?> FindAsync(string key, CancellationToken cancellationToken);

    Task SetAsync(ReviewSettingRecord setting, CancellationToken cancellationToken);
}

internal sealed class ReviewSettingsRepository(ReviewDbContext db) : IReviewSettingsRepository
{
    public Task<ReviewSettingRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == key, cancellationToken);

    public async Task SetAsync(ReviewSettingRecord setting, CancellationToken cancellationToken)
    {
        var existing = await db.Settings.SingleOrDefaultAsync(s => s.Key == setting.Key, cancellationToken);
        if (existing is null)
        {
            db.Settings.Add(setting);
        }
        else
        {
            existing.Value = setting.Value;
            existing.UpdatedById = setting.UpdatedById;
            existing.UpdatedByName = setting.UpdatedByName;
            existing.UpdatedAt = setting.UpdatedAt;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
