using Flock.Modules.Insights.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Insights.Data;

/// <summary>Insights' own records: the audit trail and the facts the dashboard and replay are built from.</summary>
public interface IInsightsRepository
{
    Task<bool> HasAsync(string eventId, CancellationToken cancellationToken);

    /// <summary>Adds an audit entry, with any facts it brings. False when the event was already recorded.</summary>
    Task<bool> AddAsync(AuditEntryRecord entry, RequestFactRecord? request, IReadOnlyList<ItemFactRecord> items, CancellationToken cancellationToken);

    /// <summary>Records a request's decision, if Insights saw the request arrive.</summary>
    Task DecideAsync(Guid requestId, string outcome, string decidedBy, bool autoApproved, string? reason, long decidedAtMs, CancellationToken cancellationToken);

    Task<IReadOnlyList<RequestFactRecord>> RequestsSinceAsync(long fromMs, CancellationToken cancellationToken);

    Task<IReadOnlyList<ItemFactRecord>> ItemsOfAsync(IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken);

    /// <summary>The audit entries of these types since a time, oldest first.</summary>
    Task<IReadOnlyList<AuditEntryRecord>> EventsSinceAsync(long fromMs, IReadOnlyCollection<string> types, CancellationToken cancellationToken);

    /// <summary>The audit trail, newest first.</summary>
    Task<IReadOnlyList<AuditEntryRecord>> AuditAsync(AuditFilter filter, int limit, CancellationToken cancellationToken);
}

internal sealed class InsightsRepository(InsightsDbContext db) : IInsightsRepository
{
    public Task<bool> HasAsync(string eventId, CancellationToken cancellationToken) =>
        db.Audit.AnyAsync(a => a.EventId == eventId, cancellationToken);

    public async Task<bool> AddAsync(AuditEntryRecord entry, RequestFactRecord? request, IReadOnlyList<ItemFactRecord> items, CancellationToken cancellationToken)
    {
        db.Audit.Add(entry);
        if (request is not null && !await db.Requests.AnyAsync(r => r.RequestId == request.RequestId, cancellationToken))
        {
            db.Requests.Add(request);
            db.Items.AddRange(items);
        }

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

    public Task DecideAsync(Guid requestId, string outcome, string decidedBy, bool autoApproved, string? reason, long decidedAtMs, CancellationToken cancellationToken) =>
        db.Requests.Where(r => r.RequestId == requestId).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Outcome, outcome)
            .SetProperty(r => r.DecidedBy, decidedBy)
            .SetProperty(r => r.AutoApproved, autoApproved)
            .SetProperty(r => r.Reason, reason)
            .SetProperty(r => r.DecidedAtMs, decidedAtMs), cancellationToken);

    public async Task<IReadOnlyList<RequestFactRecord>> RequestsSinceAsync(long fromMs, CancellationToken cancellationToken) =>
        await db.Requests.AsNoTracking().Where(r => r.SubmittedAtMs >= fromMs).OrderBy(r => r.SubmittedAtMs).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ItemFactRecord>> ItemsOfAsync(IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken)
    {
        var items = new List<ItemFactRecord>();
        foreach (var chunk in requestIds.Chunk(500))
        {
            items.AddRange(await db.Items.AsNoTracking().Where(i => chunk.Contains(i.RequestId)).ToListAsync(cancellationToken));
        }

        return items;
    }

    public async Task<IReadOnlyList<AuditEntryRecord>> EventsSinceAsync(long fromMs, IReadOnlyCollection<string> types, CancellationToken cancellationToken) =>
        await db.Audit.AsNoTracking()
            .Where(a => a.OccurredAtMs >= fromMs && types.Contains(a.Type))
            .OrderBy(a => a.OccurredAtMs)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AuditEntryRecord>> AuditAsync(AuditFilter filter, int limit, CancellationToken cancellationToken)
    {
        var query = db.Audit.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(filter.Type))
        {
            query = query.Where(a => a.Type.StartsWith(filter.Type));
        }

        if (!string.IsNullOrWhiteSpace(filter.Actor))
        {
            query = query.Where(a => a.Actor.Contains(filter.Actor));
        }

        if (!string.IsNullOrWhiteSpace(filter.Subject))
        {
            query = query.Where(a => a.Subject == filter.Subject);
        }

        if (filter.FromMs is { } from)
        {
            query = query.Where(a => a.OccurredAtMs >= from);
        }

        if (filter.BeforeMs is { } before)
        {
            query = query.Where(a => a.OccurredAtMs < before);
        }

        return await query.OrderByDescending(a => a.OccurredAtMs).ThenBy(a => a.EventId).Take(limit).ToListAsync(cancellationToken);
    }
}
