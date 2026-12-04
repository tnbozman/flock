using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Advisories.Data;

/// <summary>Data access for risk assessments. Services use this, never the DbContext directly.</summary>
public interface IAssessmentRepository
{
    Task AddAsync(AssessmentRecord assessment, CancellationToken cancellationToken);

    /// <summary>Every assessment of these packages of one ecosystem, live or not.</summary>
    Task<IReadOnlyList<AssessmentRecord>> ListForAsync(string ecosystem, IReadOnlyCollection<string> names, CancellationToken cancellationToken);

    /// <summary>The newest assessments first, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<AssessmentRecord>> ListRecentAsync(int take, CancellationToken cancellationToken);

    /// <summary>Assessments that run out after <paramref name="from"/> and no later than <paramref name="to"/>.</summary>
    Task<IReadOnlyList<AssessmentRecord>> ListExpiringAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}

internal sealed class AssessmentRepository(AdvisoriesDbContext db) : IAssessmentRepository
{
    public async Task AddAsync(AssessmentRecord assessment, CancellationToken cancellationToken)
    {
        db.Assessments.Add(assessment);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AssessmentRecord>> ListForAsync(string ecosystem, IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        var found = new List<AssessmentRecord>();
        foreach (var chunk in names.Distinct(StringComparer.Ordinal).Chunk(200))
        {
            found.AddRange(await db.Assessments.AsNoTracking()
                .Where(a => a.Ecosystem == ecosystem && chunk.Contains(a.Name))
                .ToListAsync(cancellationToken));
        }

        return found;
    }

    // Ordered here, not in SQL: SQLite (used in tests) can't order by DateTimeOffset.
    public async Task<IReadOnlyList<AssessmentRecord>> ListRecentAsync(int take, CancellationToken cancellationToken) =>
        (await db.Assessments.AsNoTracking().ToListAsync(cancellationToken))
            .OrderByDescending(a => a.At)
            .Take(take)
            .ToList();

    public async Task<IReadOnlyList<AssessmentRecord>> ListExpiringAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        // Filtered in memory: SQLite can't compare DateTimeOffset values. Assessments are few.
        [.. (await db.Assessments.AsNoTracking().ToListAsync(cancellationToken)).Where(a => a.ExpiresAt > from && a.ExpiresAt <= to)];
}
