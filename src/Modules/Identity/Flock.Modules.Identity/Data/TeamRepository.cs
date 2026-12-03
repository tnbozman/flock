using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Identity.Data;

/// <summary>A team and the people in it.</summary>
public sealed record TeamWithMembers(TeamRecord Team, IReadOnlyList<UserRecord> Members);

/// <summary>Data access for teams. Services use this, never the DbContext directly.</summary>
public interface ITeamRepository
{
    Task<TeamRecord?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Teams, optionally only those with this display name or external id.</summary>
    Task<IReadOnlyList<TeamRecord>> ListAsync(string? displayName, string? externalId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> MemberIdsAsync(Guid teamId, CancellationToken cancellationToken);

    /// <summary>How many people each team has.</summary>
    Task<IReadOnlyDictionary<Guid, int>> MemberCountsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<UserRecord>> MembersAsync(IReadOnlyCollection<Guid> teamIds, CancellationToken cancellationToken);

    Task<IReadOnlyList<TeamRecord>> TeamsOfAsync(Guid userId, CancellationToken cancellationToken);

    Task AddAsync(TeamRecord team, CancellationToken cancellationToken);

    /// <summary>Makes the team's members exactly <paramref name="userIds"/>.</summary>
    Task SetMembersAsync(Guid teamId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    Task AddMembersAsync(Guid teamId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    Task RemoveMembersAsync(Guid teamId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>Takes a person out of every team.</summary>
    Task RemoveFromAllAsync(Guid userId, CancellationToken cancellationToken);

    Task DeleteAsync(TeamRecord team, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);
}

internal sealed class TeamRepository(IdentityDbContext db) : ITeamRepository
{
    public Task<TeamRecord?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Teams.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<TeamRecord>> ListAsync(string? displayName, string? externalId, CancellationToken cancellationToken)
    {
        var query = db.Teams.AsQueryable();
        if (displayName is not null)
        {
            query = query.Where(t => t.DisplayName == displayName);
        }

        if (externalId is not null)
        {
            query = query.Where(t => t.ExternalId == externalId);
        }

        return (await query.ToListAsync(cancellationToken)).OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<Guid>> MemberIdsAsync(Guid teamId, CancellationToken cancellationToken) =>
        await db.TeamMembers.Where(m => m.TeamId == teamId).Select(m => m.UserId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, int>> MemberCountsAsync(CancellationToken cancellationToken) =>
        (await db.TeamMembers.GroupBy(m => m.TeamId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken))
        .ToDictionary(g => g.Key, g => g.Count);

    public async Task<IReadOnlyList<UserRecord>> MembersAsync(IReadOnlyCollection<Guid> teamIds, CancellationToken cancellationToken)
    {
        var ids = teamIds.ToList();
        var userIds = await db.TeamMembers.Where(m => ids.Contains(m.TeamId)).Select(m => m.UserId).Distinct().ToListAsync(cancellationToken);
        return (await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToListAsync(cancellationToken))
            .OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<TeamRecord>> TeamsOfAsync(Guid userId, CancellationToken cancellationToken)
    {
        var teamIds = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId).ToListAsync(cancellationToken);
        return (await db.Teams.AsNoTracking().Where(t => teamIds.Contains(t.Id)).ToListAsync(cancellationToken))
            .OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task AddAsync(TeamRecord team, CancellationToken cancellationToken)
    {
        db.Teams.Add(team);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetMembersAsync(Guid teamId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var current = await MemberIdsAsync(teamId, cancellationToken);
        await RemoveMembersAsync(teamId, [.. current.Except(userIds)], cancellationToken);
        await AddMembersAsync(teamId, [.. userIds.Except(current)], cancellationToken);
    }

    public async Task AddMembersAsync(Guid teamId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var current = await MemberIdsAsync(teamId, cancellationToken);
        var known = await db.Users.Where(u => userIds.Contains(u.Id)).Select(u => u.Id).ToListAsync(cancellationToken);
        foreach (var id in known.Except(current).Distinct())
        {
            db.TeamMembers.Add(new TeamMemberRecord { TeamId = teamId, UserId = id });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public Task RemoveMembersAsync(Guid teamId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.ToList();
        return db.TeamMembers.Where(m => m.TeamId == teamId && ids.Contains(m.UserId)).ExecuteDeleteAsync(cancellationToken);
    }

    public Task RemoveFromAllAsync(Guid userId, CancellationToken cancellationToken) =>
        db.TeamMembers.Where(m => m.UserId == userId).ExecuteDeleteAsync(cancellationToken);

    public async Task DeleteAsync(TeamRecord team, CancellationToken cancellationToken)
    {
        await db.TeamMembers.Where(m => m.TeamId == team.Id).ExecuteDeleteAsync(cancellationToken);
        db.Teams.Remove(team);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
