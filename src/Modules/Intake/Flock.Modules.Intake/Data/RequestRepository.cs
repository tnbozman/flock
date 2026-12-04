using Flock.Modules.Intake.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Intake.Data;

/// <summary>Data access for requests. Services use this, never the DbContext directly.</summary>
public interface IRequestRepository
{
    Task AddAsync(RequestRecord request, CancellationToken cancellationToken);

    /// <summary>A request with its items, or null.</summary>
    Task<RequestRecord?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Requests without their items, newest first.</summary>
    Task<IReadOnlyList<RequestRecord>> ListAsync(RequestStatus? status, string? requestedById, int take, CancellationToken cancellationToken);

    /// <summary>The oldest pending request with this version waiting for a decision.</summary>
    Task<Guid?> FindPendingAsync(string ecosystem, string name, string version, CancellationToken cancellationToken);

    /// <summary>Moves a request from pending to <paramref name="outcome"/>. False when it wasn't pending: someone decided first.</summary>
    Task<bool> TryCloseAsync(Guid id, RequestStatus outcome, string decidedById, string decidedByName, string reason, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Puts a decided request back to pending. False when it wasn't decided.</summary>
    Task<bool> ReopenAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Pending requests holding this version, tracked so <see cref="SaveAsync"/> writes changes to them.</summary>
    /// <summary>Who asked for a version on a request that isn't rejected, with the project each asked for.</summary>
    Task<IReadOnlyList<(string Id, string Name, string Project, Guid? TeamId)>> ListRequestersAsync(string ecosystem, string name, string version, CancellationToken cancellationToken);

    Task<IReadOnlyList<RequestRecord>> ListPendingWithAsync(string ecosystem, string name, string version, CancellationToken cancellationToken);

    /// <summary>How each request that isn't rejected uses a version: its project, team, and the lockfile's direct and development flags.</summary>
    Task<IReadOnlyList<PackageUsage>> ListUsageAsync(string ecosystem, string name, string version, CancellationToken cancellationToken);

    /// <summary>The shipped versions of each project's latest request per ecosystem that wasn't rejected.</summary>
    Task<IReadOnlyList<ProjectPackage>> ListProjectPackagesAsync(IReadOnlyList<string> projects, CancellationToken cancellationToken);

    /// <summary>Saves changes to tracked requests.</summary>
    Task SaveAsync(CancellationToken cancellationToken);
}

internal sealed class RequestRepository(IntakeDbContext db) : IRequestRepository
{
    private static readonly ItemVerdict[] Reviewable = [ItemVerdict.New, ItemVerdict.PreviouslyRejected];

    public async Task AddAsync(RequestRecord request, CancellationToken cancellationToken)
    {
        db.Requests.Add(request);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<RequestRecord?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.Requests.AsNoTracking().Include(r => r.Items).SingleOrDefaultAsync(r => r.Id == id, cancellationToken);

    public async Task<IReadOnlyList<RequestRecord>> ListAsync(RequestStatus? status, string? requestedById, int take, CancellationToken cancellationToken)
    {
        var query = db.Requests.AsNoTracking();
        if (status is { } wanted)
        {
            query = query.Where(r => r.Status == wanted);
        }

        if (requestedById is not null)
        {
            query = query.Where(r => r.RequestedById == requestedById);
        }

        // Ordered here, not in SQL: SQLite (used in tests) can't order by DateTimeOffset.
        return (await query.ToListAsync(cancellationToken)).OrderByDescending(r => r.SubmittedAt).Take(take).ToList();
    }

    public async Task<Guid?> FindPendingAsync(string ecosystem, string name, string version, CancellationToken cancellationToken)
    {
        var candidates = await db.Requests.AsNoTracking()
            .Where(r => r.Ecosystem == ecosystem && r.Status == RequestStatus.Pending
                && r.Items.Any(i => i.Name == name && i.Version == version && Reviewable.Contains(i.Verdict)))
            .Select(r => new { r.Id, r.SubmittedAt })
            .ToListAsync(cancellationToken);
        return candidates.OrderBy(r => r.SubmittedAt).Select(r => (Guid?)r.Id).FirstOrDefault();
    }

    public async Task<bool> TryCloseAsync(Guid id, RequestStatus outcome, string decidedById, string decidedByName, string reason, DateTimeOffset at, CancellationToken cancellationToken) =>
        await db.Requests
            .Where(r => r.Id == id && r.Status == RequestStatus.Pending)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Status, outcome)
                    .SetProperty(r => r.DecidedById, decidedById)
                    .SetProperty(r => r.DecidedByName, decidedByName)
                    .SetProperty(r => r.DecisionReason, reason)
                    .SetProperty(r => r.DecidedAt, at),
                cancellationToken) == 1;

    public async Task<IReadOnlyList<RequestRecord>> ListPendingWithAsync(string ecosystem, string name, string version, CancellationToken cancellationToken) =>
        await db.Requests
            .Include(r => r.Items)
            .Where(r => r.Ecosystem == ecosystem && r.Status == RequestStatus.Pending && r.Items.Any(i => i.Name == name && i.Version == version))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<(string Id, string Name, string Project, Guid? TeamId)>> ListRequestersAsync(string ecosystem, string name, string version, CancellationToken cancellationToken) =>
        (await db.Requests.AsNoTracking()
            .Where(r => r.Ecosystem == ecosystem && r.Status != RequestStatus.Rejected && r.Items.Any(i => i.Name == name && i.Version == version))
            .Select(r => new { r.RequestedById, r.RequestedByName, r.Project, r.TeamId })
            .ToListAsync(cancellationToken))
            .DistinctBy(r => (r.RequestedById, r.Project, r.TeamId))
            .Select(r => (r.RequestedById, r.RequestedByName, r.Project, r.TeamId))
            .ToList();

    public async Task<IReadOnlyList<PackageUsage>> ListUsageAsync(string ecosystem, string name, string version, CancellationToken cancellationToken) =>
        (await db.Requests.AsNoTracking()
            .Where(r => r.Ecosystem == ecosystem && r.Status != RequestStatus.Rejected)
            .SelectMany(r => r.Items.Where(i => i.Name == name && i.Version == version), (r, i) => new { r.Project, r.TeamName, i.Direct, i.Development })
            .ToListAsync(cancellationToken))
            .Select(u => new PackageUsage(u.Project, u.TeamName, u.Direct, u.Development))
            .Distinct()
            .OrderBy(u => u.Project, StringComparer.Ordinal)
            .ToList();

    public async Task<IReadOnlyList<ProjectPackage>> ListProjectPackagesAsync(IReadOnlyList<string> projects, CancellationToken cancellationToken)
    {
        if (projects.Count == 0)
        {
            return [];
        }

        var wanted = projects.Distinct(StringComparer.Ordinal).ToList();
        var requests = await db.Requests.AsNoTracking()
            .Where(r => wanted.Contains(r.Project) && r.Status != RequestStatus.Rejected)
            .Select(r => new { r.Id, r.Project, r.Ecosystem, r.SubmittedAt })
            .ToListAsync(cancellationToken);
        var latest = requests
            .GroupBy(r => (r.Project, r.Ecosystem))
            .Select(g => g.OrderByDescending(r => r.SubmittedAt).ThenByDescending(r => r.Id).First())
            .ToDictionary(r => r.Id);
        var ids = latest.Keys.ToList();
        var items = await db.Items.AsNoTracking()
            .Where(i => ids.Contains(i.RequestId) && !i.Development)
            .Select(i => new { i.RequestId, i.Name, i.Version, i.Direct })
            .ToListAsync(cancellationToken);
        return [.. items
            .Select(i => new ProjectPackage(latest[i.RequestId].Project, latest[i.RequestId].Ecosystem, i.Name, i.Version, i.Direct))
            .Distinct()
            .OrderBy(p => p.Project, StringComparer.Ordinal).ThenBy(p => p.Ecosystem, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal)];
    }

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public async Task<bool> ReopenAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Requests
            .Where(r => r.Id == id && (r.Status == RequestStatus.Approved || r.Status == RequestStatus.Rejected))
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Status, RequestStatus.Pending)
                    .SetProperty(r => r.DecidedById, (string?)null)
                    .SetProperty(r => r.DecidedByName, (string?)null)
                    .SetProperty(r => r.DecisionReason, (string?)null)
                    .SetProperty(r => r.DecidedAt, (DateTimeOffset?)null),
                cancellationToken) == 1;
}
