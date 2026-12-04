using System.Text.RegularExpressions;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Identity.Contracts;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Assurance.Services;

/// <summary>
/// A group to create, or what a group should look like after a change. Lists replace what is there.
/// </summary>
/// <param name="Key">Stable, and what a GRC platform knows the group by (an asset's <c>ref_id</c>). Set once, at creation.</param>
/// <param name="Name">What people call it, such as Payments.</param>
/// <param name="Kind"><c>application</c> or <c>portfolio</c>.</param>
/// <param name="Parent">The portfolio it sits in.</param>
/// <param name="OwnerTeamId">The team that owns it. Its team leads manage it, if it's an application.</param>
/// <param name="Criticality"><c>low</c>, <c>medium</c>, <c>high</c> or <c>critical</c>.</param>
/// <param name="InternetFacing">Reachable from the internet, which shortens patch windows.</param>
/// <param name="Environments">Where it deploys, such as production and staging.</param>
/// <param name="Projects">Lockfile projects, named as on requests. Applications only.</param>
/// <param name="Repositories">Source repositories, such as <c>github.com/acme/payments-api</c>. Applications only.</param>
public sealed record GroupInput(
    string? Key,
    string Name,
    string Kind,
    string? Parent,
    Guid? OwnerTeamId,
    string Criticality,
    bool InternetFacing,
    IReadOnlyList<string>? Environments,
    IReadOnlyList<string>? Projects,
    IReadOnlyList<string>? Repositories);

/// <summary>The team that owns a group.</summary>
public sealed record GroupOwner(Guid Id, string Name);

/// <summary>
/// A group as people see it. <c>AllProjects</c> adds the projects of every group nested in it, each once;
/// <c>CanManage</c> says whether the person asking may change it.
/// </summary>
public sealed record GroupView(
    string Key,
    string Name,
    string Kind,
    string? Parent,
    GroupOwner? Owner,
    string Criticality,
    bool InternetFacing,
    IReadOnlyList<string> Environments,
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> Repositories,
    IReadOnlyList<string> AllProjects,
    bool CanManage,
    string UpdatedBy,
    DateTimeOffset UpdatedAt);

/// <summary>Who is asking, and what their roles let them do with groups.</summary>
/// <param name="Person">The signed-in person.</param>
/// <param name="Administers">Holds <see cref="FlockPolicies.Administer"/>: creates, deletes, moves and re-owns any group.</param>
/// <param name="LeadsTeams">Holds <see cref="FlockPolicies.Review"/>: manages applications their own teams own.</param>
public sealed record GroupActor(PersonRef Person, bool Administers, bool LeadsTeams);

/// <summary>
/// Groups gather projects into what people report on: applications, and portfolios of them. Admins create
/// them; a team lead manages their own team's applications. Every change is an event, so it's audited.
/// </summary>
public interface IGroupService
{
    Task<IReadOnlyList<GroupView>> ListAsync(GroupActor actor, CancellationToken cancellationToken);

    Task<Result<GroupView>> GetAsync(GroupActor actor, string key, CancellationToken cancellationToken);

    Task<Result<GroupView>> CreateAsync(GroupActor actor, GroupInput input, CancellationToken cancellationToken);

    Task<Result<GroupView>> UpdateAsync(GroupActor actor, string key, GroupInput input, CancellationToken cancellationToken);

    Task<Result<bool>> DeleteAsync(GroupActor actor, string key, CancellationToken cancellationToken);

    /// <summary>Every project in the group and the groups nested in it, each once.</summary>
    Task<Result<IReadOnlyList<string>>> ProjectsOfAsync(string key, CancellationToken cancellationToken);

    Task<IReadOnlyList<GroupRef>> GroupsOfProjectAsync(string project, CancellationToken cancellationToken);
}

internal sealed partial class GroupService(
    IGroupRepository repository,
    ISender sender,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<GroupService> logger) : IGroupService
{
    public const string EventSource = "/flock/assurance";
    private const int MaxMembers = 200;
    private const int MaxEnvironments = 10;
    private static readonly string[] Criticalities = ["low", "medium", "high", "critical"];

    public async Task<IReadOnlyList<GroupView>> ListAsync(GroupActor actor, CancellationToken cancellationToken)
    {
        var groups = await repository.ListAsync(cancellationToken);
        var members = await repository.MembersAsync(cancellationToken);
        var teams = await TeamsLedByAsync(actor, cancellationToken);
        return [.. groups.Select(g => View(g, groups, members, actor, teams))];
    }

    public async Task<Result<GroupView>> GetAsync(GroupActor actor, string key, CancellationToken cancellationToken)
    {
        var groups = await repository.ListAsync(cancellationToken);
        if (groups.FirstOrDefault(g => g.Key == key) is not { } group)
        {
            return NotFound(key);
        }

        return View(group, groups, await repository.MembersAsync(cancellationToken), actor, await TeamsLedByAsync(actor, cancellationToken));
    }

    public async Task<Result<GroupView>> CreateAsync(GroupActor actor, GroupInput input, CancellationToken cancellationToken)
    {
        if (!actor.Administers)
        {
            return new Error(AssuranceErrors.GroupForbidden, "Only admins create groups.");
        }

        if (input.Key is null || !KeyPattern().IsMatch(input.Key))
        {
            return Invalid("A key is 1 to 64 letters, digits, dots, dashes or underscores, starting with a letter or digit, such as payments or APP-0042.");
        }

        var groups = await repository.ListAsync(cancellationToken);
        var checkedInput = await CheckAsync(input, input.Key, groups, cancellationToken);
        if (!checkedInput.IsSuccess)
        {
            return checkedInput.Error!;
        }

        var (owner, members) = checkedInput.Value;
        var now = clock.GetUtcNow();
        var group = new GroupRecord
        {
            Key = input.Key,
            Name = input.Name.Trim(),
            Kind = Kind(input.Kind)!.Value.ToString(),
            ParentKey = Blank(input.Parent),
            OwnerTeamId = owner?.Id,
            OwnerTeamName = owner?.Name,
            Criticality = input.Criticality.ToLowerInvariant(),
            InternetFacing = input.InternetFacing,
            Environments = string.Join(' ', Environments(input)),
            UpdatedBy = actor.Person.Name,
            UpdatedAt = now,
        };
        if (!await repository.AddAsync(group, members, cancellationToken))
        {
            return new Error(AssuranceErrors.GroupExists, $"A group with the key {input.Key} already exists.");
        }

        LogChanged(logger, group.Key, "created", actor.Person.Id);
        await events.PublishAsync(EventSource, new GroupChanged(group.Key, group.Name, Kind(group.Kind)!.Value, "created", Describe(null, [], group, members), actor.Person.Name), cancellationToken);
        return await GetAsync(actor, group.Key, cancellationToken);
    }

    public async Task<Result<GroupView>> UpdateAsync(GroupActor actor, string key, GroupInput input, CancellationToken cancellationToken)
    {
        if (await repository.FindAsync(key, cancellationToken) is not { } group)
        {
            return NotFound(key);
        }

        var before = Copy(group);
        var beforeMembers = await repository.MembersOfAsync(key, cancellationToken);
        var leads = await TeamsLedByAsync(actor, cancellationToken);
        if (!actor.Administers)
        {
            if (!CanManage(group, actor, leads))
            {
                return new Error(AssuranceErrors.GroupForbidden, "A team lead manages only applications their own team owns.");
            }

            if (!string.Equals(Kind(input.Kind)?.ToString(), group.Kind, StringComparison.Ordinal) || Blank(input.Parent) != group.ParentKey || input.OwnerTeamId != group.OwnerTeamId)
            {
                return new Error(AssuranceErrors.GroupForbidden, "Only admins change a group's kind, portfolio or owning team.");
            }
        }

        if (input.Key is not null && input.Key != key)
        {
            return Invalid("A group's key never changes: a GRC platform knows it by that key.");
        }

        var groups = await repository.ListAsync(cancellationToken);
        var checkedInput = await CheckAsync(input, key, groups, cancellationToken);
        if (!checkedInput.IsSuccess)
        {
            return checkedInput.Error!;
        }

        var (owner, members) = checkedInput.Value;
        group.Name = input.Name.Trim();
        group.Kind = Kind(input.Kind)!.Value.ToString();
        group.ParentKey = Blank(input.Parent);
        group.OwnerTeamId = owner?.Id;
        group.OwnerTeamName = owner?.Id == before.OwnerTeamId ? before.OwnerTeamName ?? owner?.Name : owner?.Name;
        group.Criticality = input.Criticality.ToLowerInvariant();
        group.InternetFacing = input.InternetFacing;
        group.Environments = string.Join(' ', Environments(input));
        group.UpdatedBy = actor.Person.Name;
        group.UpdatedAt = clock.GetUtcNow();
        var changes = Describe(before, beforeMembers, group, members);
        await repository.SaveAsync(group, members, cancellationToken);
        if (changes.Count > 0)
        {
            LogChanged(logger, group.Key, "updated", actor.Person.Id);
            await events.PublishAsync(EventSource, new GroupChanged(group.Key, group.Name, Kind(group.Kind)!.Value, "updated", changes, actor.Person.Name), cancellationToken);
        }

        return await GetAsync(actor, group.Key, cancellationToken);
    }

    public async Task<Result<bool>> DeleteAsync(GroupActor actor, string key, CancellationToken cancellationToken)
    {
        if (!actor.Administers)
        {
            return new Error(AssuranceErrors.GroupForbidden, "Only admins delete groups.");
        }

        if (await repository.FindAsync(key, cancellationToken) is not { } group)
        {
            return NotFound(key);
        }

        if ((await repository.ListAsync(cancellationToken)).Any(g => g.ParentKey == key))
        {
            return new Error(AssuranceErrors.GroupNotEmpty, $"{group.Name} still holds other groups. Move them out first.");
        }

        await repository.DeleteAsync(group, cancellationToken);
        LogChanged(logger, key, "deleted", actor.Person.Id);
        await events.PublishAsync(EventSource, new GroupChanged(key, group.Name, Kind(group.Kind)!.Value, "deleted", [$"deleted {group.Name}"], actor.Person.Name), cancellationToken);
        return true;
    }

    public async Task<Result<IReadOnlyList<string>>> ProjectsOfAsync(string key, CancellationToken cancellationToken)
    {
        var groups = await repository.ListAsync(cancellationToken);
        if (groups.All(g => g.Key != key))
        {
            return NotFound(key);
        }

        return Result<IReadOnlyList<string>>.Success(AllProjects(key, groups, await repository.MembersAsync(cancellationToken)));
    }

    public async Task<IReadOnlyList<GroupRef>> GroupsOfProjectAsync(string project, CancellationToken cancellationToken) =>
        [.. (await repository.GroupsWithProjectAsync(project, cancellationToken)).Select(g => new GroupRef(g.Key, g.Name, Kind(g.Kind)!.Value))];

    /// <summary>Checks everything but the key and who may do it; returns the owning team and the new members.</summary>
    private async Task<Result<(GroupOwner? Owner, IReadOnlyList<GroupMemberRecord> Members)>> CheckAsync(
        GroupInput input, string key, IReadOnlyList<GroupRecord> groups, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 200)
        {
            return Invalid("Give the group a name of up to 200 characters.");
        }

        if (Kind(input.Kind) is not { } kind)
        {
            return Invalid("A group is an application or a portfolio.");
        }

        if (!Criticalities.Contains(input.Criticality?.ToLowerInvariant(), StringComparer.Ordinal))
        {
            return Invalid("Criticality is low, medium, high or critical.");
        }

        var environments = Environments(input);
        if (environments.Count > MaxEnvironments || environments.Any(e => e.Length > 40 || !KeyPattern().IsMatch(e)))
        {
            return Invalid($"Up to {MaxEnvironments} environments, each a single word such as production.");
        }

        var projects = Clean(input.Projects);
        var repositories = Clean(input.Repositories);
        if (kind == GroupKind.Portfolio && (projects.Count > 0 || repositories.Count > 0))
        {
            return Invalid("A portfolio holds applications and other portfolios, not projects. Put the projects in an application.");
        }

        if (projects.Count + repositories.Count > MaxMembers || projects.Concat(repositories).Any(v => v.Length > 200))
        {
            return Invalid($"Up to {MaxMembers} projects and repositories, each up to 200 characters.");
        }

        if (Blank(input.Parent) is { } parentKey)
        {
            if (groups.FirstOrDefault(g => g.Key == parentKey) is not { } parent)
            {
                return Invalid($"There's no group {parentKey} to put it in.");
            }

            if (parent.Kind != nameof(GroupKind.Portfolio))
            {
                return new Error(AssuranceErrors.GroupCycle, $"{parent.Name} is an application. Groups sit in portfolios.");
            }

            for (var at = parent; at is not null; at = groups.FirstOrDefault(g => g.Key == at.ParentKey))
            {
                if (at.Key == key)
                {
                    return new Error(AssuranceErrors.GroupCycle, "A group can't sit inside itself.");
                }
            }
        }

        if (kind == GroupKind.Application && groups.Any(g => g.ParentKey == key))
        {
            return new Error(AssuranceErrors.GroupCycle, "Groups sit inside it, so it must stay a portfolio.");
        }

        GroupOwner? owner = null;
        if (input.OwnerTeamId is { } teamId)
        {
            var team = (await sender.SendAsync(new GetTeams(), cancellationToken)).FirstOrDefault(t => t.Id == teamId);
            var existing = groups.FirstOrDefault(g => g.Key == key);
            if (team is null && existing?.OwnerTeamId != teamId)
            {
                return Invalid("There's no such team. Teams come from your identity provider through provisioning.");
            }

            owner = new GroupOwner(teamId, team?.Name ?? existing?.OwnerTeamName ?? teamId.ToString());
        }

        IReadOnlyList<GroupMemberRecord> members =
        [
            .. projects.Select(p => new GroupMemberRecord { GroupKey = key, Kind = GroupMemberKinds.Project, Value = p }),
            .. repositories.Select(r => new GroupMemberRecord { GroupKey = key, Kind = GroupMemberKinds.Repository, Value = r }),
        ];
        return (owner, members);
    }

    private static GroupView View(GroupRecord group, IReadOnlyList<GroupRecord> groups, IReadOnlyList<GroupMemberRecord> members, GroupActor actor, IReadOnlySet<Guid> leads)
    {
        var own = members.Where(m => m.GroupKey == group.Key).ToList();
        return new GroupView(
            group.Key,
            group.Name,
            group.Kind.ToLowerInvariant(),
            group.ParentKey,
            group.OwnerTeamId is { } id ? new GroupOwner(id, group.OwnerTeamName ?? id.ToString()) : null,
            group.Criticality,
            group.InternetFacing,
            group.Environments.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            [.. own.Where(m => m.Kind == GroupMemberKinds.Project).Select(m => m.Value).Order(StringComparer.Ordinal)],
            [.. own.Where(m => m.Kind == GroupMemberKinds.Repository).Select(m => m.Value).Order(StringComparer.Ordinal)],
            AllProjects(group.Key, groups, members),
            actor.Administers || CanManage(group, actor, leads),
            group.UpdatedBy,
            group.UpdatedAt);
    }

    private static bool CanManage(GroupRecord group, GroupActor actor, IReadOnlySet<Guid> leads) =>
        actor.LeadsTeams && group.Kind == nameof(GroupKind.Application) && group.OwnerTeamId is { } team && leads.Contains(team);

    private async Task<IReadOnlySet<Guid>> TeamsLedByAsync(GroupActor actor, CancellationToken cancellationToken) =>
        actor.LeadsTeams
            ? (await sender.SendAsync(new GetTeamsOf(actor.Person.Id), cancellationToken)).Select(t => t.Id).ToHashSet()
            : new HashSet<Guid>();

    /// <summary>The projects of a group and every group under it, each once. Guards against a cycle in stored data.</summary>
    internal static IReadOnlyList<string> AllProjects(string key, IReadOnlyList<GroupRecord> groups, IReadOnlyList<GroupMemberRecord> members)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>([key]);
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            if (!seen.Add(at))
            {
                continue;
            }

            foreach (var child in groups.Where(g => g.ParentKey == at))
            {
                queue.Enqueue(child.Key);
            }
        }

        return [.. members.Where(m => m.Kind == GroupMemberKinds.Project && seen.Contains(m.GroupKey)).Select(m => m.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>What changed, in words: the audit trail's view of a group change.</summary>
    private static List<string> Describe(GroupRecord? before, IReadOnlyList<GroupMemberRecord> beforeMembers, GroupRecord after, IReadOnlyList<GroupMemberRecord> afterMembers)
    {
        var changes = new List<string>();
        void Field(string what, string? from, string? to)
        {
            if (!string.Equals(from, to, StringComparison.Ordinal))
            {
                changes.Add(before is null ? $"{what} {to ?? "none"}" : $"{what} {from ?? "none"} -> {to ?? "none"}");
            }
        }

        Field("name", before?.Name, after.Name);
        Field("kind", before?.Kind.ToLowerInvariant(), after.Kind.ToLowerInvariant());
        Field("portfolio", before?.ParentKey, after.ParentKey);
        Field("owner", before?.OwnerTeamName, after.OwnerTeamName);
        Field("criticality", before?.Criticality, after.Criticality);
        Field("internet-facing", before is null ? null : Yes(before.InternetFacing), Yes(after.InternetFacing));
        Field("environments", before?.Environments, after.Environments.Length == 0 && before is null ? null : after.Environments);
        foreach (var kind in new[] { GroupMemberKinds.Project, GroupMemberKinds.Repository })
        {
            var from = beforeMembers.Where(m => m.Kind == kind).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
            var to = afterMembers.Where(m => m.Kind == kind).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
            changes.AddRange(to.Except(from).Order(StringComparer.Ordinal).Select(v => $"added {kind} {v}"));
            changes.AddRange(from.Except(to).Order(StringComparer.Ordinal).Select(v => $"removed {kind} {v}"));
        }

        return changes;
    }

    private static string Yes(bool value) => value ? "yes" : "no";

    private static GroupRecord Copy(GroupRecord g) => new()
    {
        Key = g.Key,
        Name = g.Name,
        Kind = g.Kind,
        ParentKey = g.ParentKey,
        OwnerTeamId = g.OwnerTeamId,
        OwnerTeamName = g.OwnerTeamName,
        Criticality = g.Criticality,
        InternetFacing = g.InternetFacing,
        Environments = g.Environments,
        UpdatedBy = g.UpdatedBy,
        UpdatedAt = g.UpdatedAt,
    };

    internal static GroupKind? Kind(string? kind) =>
        Enum.TryParse<GroupKind>(kind, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !int.TryParse(kind, out _) ? parsed : null;

    private static List<string> Environments(GroupInput input) => Clean(input.Environments).Select(e => e.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();

    private static List<string> Clean(IReadOnlyList<string>? values) =>
        values is null ? [] : [.. values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.Ordinal)];

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Error NotFound(string key) => new(AssuranceErrors.GroupNotFound, $"There's no group {key}.");

    private static Error Invalid(string message) => new(AssuranceErrors.InvalidGroup, message);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex KeyPattern();

    [LoggerMessage(EventId = 12001, Level = LogLevel.Information, Message = "Group {Key} {Change} by {PersonId}")]
    private static partial void LogChanged(ILogger logger, string key, string change, string personId);
}
