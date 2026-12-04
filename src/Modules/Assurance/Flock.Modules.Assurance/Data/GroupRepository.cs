using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Assurance.Data;

/// <summary>Groups and their members.</summary>
public interface IGroupRepository
{
    Task<IReadOnlyList<GroupRecord>> ListAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<GroupMemberRecord>> MembersAsync(CancellationToken cancellationToken);

    Task<GroupRecord?> FindAsync(string key, CancellationToken cancellationToken);

    Task<IReadOnlyList<GroupMemberRecord>> MembersOfAsync(string key, CancellationToken cancellationToken);

    /// <summary>The keys of the applications <paramref name="project"/> is a member of.</summary>
    Task<IReadOnlyList<GroupRecord>> GroupsWithProjectAsync(string project, CancellationToken cancellationToken);

    /// <summary>Adds a group with its members. False when the key is taken.</summary>
    Task<bool> AddAsync(GroupRecord group, IReadOnlyList<GroupMemberRecord> members, CancellationToken cancellationToken);

    /// <summary>Saves changes to a tracked group and replaces its members.</summary>
    Task SaveAsync(GroupRecord group, IReadOnlyList<GroupMemberRecord> members, CancellationToken cancellationToken);

    Task DeleteAsync(GroupRecord group, CancellationToken cancellationToken);
}

internal sealed class GroupRepository(AssuranceDbContext db) : IGroupRepository
{
    public async Task<IReadOnlyList<GroupRecord>> ListAsync(CancellationToken cancellationToken) =>
        await db.Groups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<GroupMemberRecord>> MembersAsync(CancellationToken cancellationToken) =>
        await db.Members.AsNoTracking().ToListAsync(cancellationToken);

    public Task<GroupRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        db.Groups.SingleOrDefaultAsync(g => g.Key == key, cancellationToken);

    public async Task<IReadOnlyList<GroupMemberRecord>> MembersOfAsync(string key, CancellationToken cancellationToken) =>
        await db.Members.AsNoTracking().Where(m => m.GroupKey == key).OrderBy(m => m.Kind).ThenBy(m => m.Value).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<GroupRecord>> GroupsWithProjectAsync(string project, CancellationToken cancellationToken)
    {
        var keys = await db.Members.AsNoTracking()
            .Where(m => m.Kind == GroupMemberKinds.Project && m.Value == project)
            .Select(m => m.GroupKey)
            .ToListAsync(cancellationToken);
        return await db.Groups.AsNoTracking().Where(g => keys.Contains(g.Key)).OrderBy(g => g.Name).ToListAsync(cancellationToken);
    }

    public async Task<bool> AddAsync(GroupRecord group, IReadOnlyList<GroupMemberRecord> members, CancellationToken cancellationToken)
    {
        if (await db.Groups.AnyAsync(g => g.Key == group.Key, cancellationToken))
        {
            return false;
        }

        db.Groups.Add(group);
        db.Members.AddRange(members);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // Someone else took the key first.
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task SaveAsync(GroupRecord group, IReadOnlyList<GroupMemberRecord> members, CancellationToken cancellationToken)
    {
        var current = await db.Members.Where(m => m.GroupKey == group.Key).ToListAsync(cancellationToken);
        static string Id(GroupMemberRecord m) => $"{m.Kind}\n{m.Value}";
        var wanted = members.Select(Id).ToHashSet(StringComparer.Ordinal);
        var kept = current.Select(Id).ToHashSet(StringComparer.Ordinal);
        db.Members.RemoveRange(current.Where(m => !wanted.Contains(Id(m))));
        db.Members.AddRange(members.Where(m => !kept.Contains(Id(m))));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(GroupRecord group, CancellationToken cancellationToken)
    {
        db.Members.RemoveRange(await db.Members.Where(m => m.GroupKey == group.Key).ToListAsync(cancellationToken));
        db.Groups.Remove(group);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>What a group member is.</summary>
public static class GroupMemberKinds
{
    public const string Project = "project";

    public const string Repository = "repository";
}
