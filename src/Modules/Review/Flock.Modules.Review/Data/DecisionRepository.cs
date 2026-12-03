using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Review.Data;

/// <summary>Data access for decisions. Services use this, never the DbContext directly.</summary>
public interface IDecisionRepository
{
    Task AddAsync(DecisionRecord decision, CancellationToken cancellationToken);

    Task<IReadOnlyList<DecisionRecord>> ListForRequestAsync(Guid requestId, CancellationToken cancellationToken);
}

internal sealed class DecisionRepository(ReviewDbContext db) : IDecisionRepository
{
    public async Task AddAsync(DecisionRecord decision, CancellationToken cancellationToken)
    {
        db.Decisions.Add(decision);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DecisionRecord>> ListForRequestAsync(Guid requestId, CancellationToken cancellationToken) =>
        (await db.Decisions.AsNoTracking().Where(d => d.RequestId == requestId).ToListAsync(cancellationToken))
            .OrderBy(d => d.At)
            .ToList();
}
