using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Assurance.Data;

/// <summary>Facts, risk profiles and sealed days.</summary>
public interface IEvidenceRepository
{
    /// <summary>Adds a fact once. False when it was already recorded.</summary>
    Task<bool> AddFactAsync(EvidenceFactRecord fact, CancellationToken cancellationToken);

    Task<EvidenceFactRecord?> FindFactAsync(string kind, string subject, CancellationToken cancellationToken);

    /// <summary>Facts from <paramref name="fromMs"/> up to (not including) <paramref name="toMs"/>, oldest first.</summary>
    Task<IReadOnlyList<EvidenceFactRecord>> FactsAsync(long fromMs, long toMs, CancellationToken cancellationToken);

    /// <summary>Facts of these kinds before <paramref name="toMs"/>, oldest first: the history a check needs.</summary>
    Task<IReadOnlyList<EvidenceFactRecord>> FactsOfKindsBeforeAsync(IReadOnlyCollection<string> kinds, long toMs, CancellationToken cancellationToken);

    /// <summary>The submissions of these requests, wherever they fell.</summary>
    Task<IReadOnlyList<EvidenceFactRecord>> SubmissionsAsync(IReadOnlyCollection<string> requestIds, CancellationToken cancellationToken);

    /// <summary>The latest fact of these kinds, if any.</summary>
    Task<EvidenceFactRecord?> LatestOfKindsAsync(IReadOnlyCollection<string> kinds, CancellationToken cancellationToken);

    /// <summary>The oldest fact's time, if any.</summary>
    Task<long?> FirstFactAtAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<RiskProfileRecord>> ProfilesBeforeAsync(long toMs, CancellationToken cancellationToken);

    Task AddProfileAsync(RiskProfileRecord profile, CancellationToken cancellationToken);

    Task<SealedDayRecord?> DayAsync(string date, CancellationToken cancellationToken);

    Task<SealedDayRecord?> LatestDayAsync(CancellationToken cancellationToken);

    /// <summary>The oldest sealed day kept, if any: where evidence begins.</summary>
    Task<string?> FirstDayAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<SealedDayRecord>> DaysAsync(string from, string to, CancellationToken cancellationToken);

    /// <summary>Adds a sealed day. False when another replica sealed it first.</summary>
    Task<bool> AddDayAsync(SealedDayRecord day, CancellationToken cancellationToken);

    /// <summary>Deletes facts and sealed days older than the retention period.</summary>
    Task<int> PurgeAsync(long beforeMs, string beforeDate, CancellationToken cancellationToken);
}

internal sealed class EvidenceRepository(AssuranceDbContext db) : IEvidenceRepository
{
    public async Task<bool> AddFactAsync(EvidenceFactRecord fact, CancellationToken cancellationToken)
    {
        if (await db.Facts.AnyAsync(f => f.Id == fact.Id, cancellationToken))
        {
            return false;
        }

        db.Facts.Add(fact);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // Another replica recorded the same event first.
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public Task<EvidenceFactRecord?> FindFactAsync(string kind, string subject, CancellationToken cancellationToken) =>
        db.Facts.AsNoTracking().Where(f => f.Kind == kind && f.Subject == subject).OrderBy(f => f.OccurredAtMs).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<EvidenceFactRecord>> FactsAsync(long fromMs, long toMs, CancellationToken cancellationToken) =>
        await db.Facts.AsNoTracking().Where(f => f.OccurredAtMs >= fromMs && f.OccurredAtMs < toMs)
            .OrderBy(f => f.OccurredAtMs).ThenBy(f => f.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EvidenceFactRecord>> FactsOfKindsBeforeAsync(IReadOnlyCollection<string> kinds, long toMs, CancellationToken cancellationToken) =>
        await db.Facts.AsNoTracking().Where(f => kinds.Contains(f.Kind) && f.OccurredAtMs < toMs)
            .OrderBy(f => f.OccurredAtMs).ThenBy(f => f.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EvidenceFactRecord>> SubmissionsAsync(IReadOnlyCollection<string> requestIds, CancellationToken cancellationToken)
    {
        var found = new List<EvidenceFactRecord>();
        foreach (var chunk in requestIds.Distinct(StringComparer.Ordinal).Chunk(500))
        {
            found.AddRange(await db.Facts.AsNoTracking().Where(f => f.Kind == "request-submitted" && chunk.Contains(f.Subject)).ToListAsync(cancellationToken));
        }

        return found;
    }

    public Task<EvidenceFactRecord?> LatestOfKindsAsync(IReadOnlyCollection<string> kinds, CancellationToken cancellationToken) =>
        db.Facts.AsNoTracking().Where(f => kinds.Contains(f.Kind)).OrderByDescending(f => f.OccurredAtMs).ThenByDescending(f => f.Id).FirstOrDefaultAsync(cancellationToken);

    public async Task<long?> FirstFactAtAsync(CancellationToken cancellationToken) =>
        await db.Facts.AnyAsync(cancellationToken) ? await db.Facts.MinAsync(f => f.OccurredAtMs, cancellationToken) : null;

    public async Task<IReadOnlyList<RiskProfileRecord>> ProfilesBeforeAsync(long toMs, CancellationToken cancellationToken) =>
        await db.RiskProfiles.AsNoTracking().Where(p => p.ApprovedAtMs < toMs).OrderBy(p => p.ApprovedAtMs).ToListAsync(cancellationToken);

    public async Task AddProfileAsync(RiskProfileRecord profile, CancellationToken cancellationToken)
    {
        db.RiskProfiles.Add(profile);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<SealedDayRecord?> DayAsync(string date, CancellationToken cancellationToken) =>
        db.Days.AsNoTracking().SingleOrDefaultAsync(d => d.Date == date, cancellationToken);

    public Task<SealedDayRecord?> LatestDayAsync(CancellationToken cancellationToken) =>
        db.Days.AsNoTracking().OrderByDescending(d => d.Date).FirstOrDefaultAsync(cancellationToken);

    public Task<string?> FirstDayAsync(CancellationToken cancellationToken) =>
        db.Days.AsNoTracking().OrderBy(d => d.Date).Select(d => d.Date).FirstOrDefaultAsync(cancellationToken);

#pragma warning disable CA1309 // yyyy-MM-dd compares the same either way, and EF translates only string.Compare.
    public async Task<IReadOnlyList<SealedDayRecord>> DaysAsync(string from, string to, CancellationToken cancellationToken) =>
        await db.Days.AsNoTracking()
            .Where(d => string.Compare(d.Date, from) >= 0 && string.Compare(d.Date, to) <= 0)
            .OrderByDescending(d => d.Date)
            .ToListAsync(cancellationToken);
#pragma warning restore CA1309

    public async Task<bool> AddDayAsync(SealedDayRecord day, CancellationToken cancellationToken)
    {
        db.Days.Add(day);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<int> PurgeAsync(long beforeMs, string beforeDate, CancellationToken cancellationToken)
    {
        // The review policy's history stays: it says which policy was in force when the oldest kept day began.
        var facts = await db.Facts.Where(f => f.OccurredAtMs < beforeMs && f.Kind != "policy-changed" && f.Kind != "policy-observed").ExecuteDeleteAsync(cancellationToken);
#pragma warning disable CA1309 // as above
        var days = await db.Days.Where(d => string.Compare(d.Date, beforeDate) < 0).ExecuteDeleteAsync(cancellationToken);
#pragma warning restore CA1309
        return facts + days;
    }
}
