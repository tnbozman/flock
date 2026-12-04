using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;

namespace Flock.Modules.Assurance.Contracts;

/// <summary>Stable error codes Assurance returns. Documented in <c>docs/errors.md</c>.</summary>
public static class AssuranceErrors
{
    /// <summary>No group has that key.</summary>
    public const string GroupNotFound = "assurance.group-not-found";

    /// <summary>A group with that key already exists.</summary>
    public const string GroupExists = "assurance.group-exists";

    /// <summary>A group that breaks a rule: a bad key, an unknown kind, team, criticality or parent, or too many projects.</summary>
    public const string InvalidGroup = "assurance.invalid-group";

    /// <summary>A parent that would put a group inside itself, or a parent that isn't a portfolio.</summary>
    public const string GroupCycle = "assurance.group-cycle";

    /// <summary>A group that still holds other groups can't be deleted.</summary>
    public const string GroupNotEmpty = "assurance.group-not-empty";

    /// <summary>
    /// The person may not make this change: only admins create, delete, move or re-own groups, and a team
    /// lead manages only applications their own team owns.
    /// </summary>
    public const string GroupForbidden = "assurance.group-forbidden";

    /// <summary>A date that isn't <c>yyyy-MM-dd</c>, is in the future, or is older than evidence is kept.</summary>
    public const string InvalidDate = "assurance.invalid-date";

    /// <summary>That day hasn't been sealed: it isn't over yet, or flock has no signing key.</summary>
    public const string DayNotSealed = "assurance.day-not-sealed";
}

/// <summary>What a group gathers.</summary>
public enum GroupKind
{
    /// <summary>Repositories and lockfile projects that ship as one product.</summary>
    Application,

    /// <summary>Applications and other portfolios: a business unit, or a line of products.</summary>
    Portfolio,
}

/// <summary>A group, as other modules show it.</summary>
public sealed record GroupRef(string Key, string Name, GroupKind Kind);

/// <summary>
/// Every lockfile project in a group, counted once: its own, and those of the groups nested in it.
/// Fails with <see cref="AssuranceErrors.GroupNotFound"/>.
/// </summary>
public sealed record GetGroupProjects(string Key) : IRequest<Result<IReadOnlyList<string>>>;

/// <summary>The applications a project is part of (a shared library can be in several).</summary>
public sealed record FindGroupsOfProject(string Project) : IRequest<IReadOnlyList<GroupRef>>;

/// <summary>
/// A group was created, changed or deleted. <see cref="Changes"/> says what changed, in words, so the
/// audit trail shows who moved a project in or out and when.
/// </summary>
public sealed record GroupChanged(string Key, string Name, GroupKind Kind, string Change, IReadOnlyList<string> Changes, string ChangedBy) : IIntegrationEvent
{
    public static string EventType => "flock.assurance.group-changed.v1";

    public string Subject => $"group:{Key}";
}

/// <summary>A cyber lead approved the review policy in force as flock's risk profile, the policy every sealed day is checked against.</summary>
public sealed record RiskProfileApproved(string Sha256, string ApprovedBy) : IIntegrationEvent
{
    public static string EventType => "flock.assurance.risk-profile-approved.v1";

    public string Subject => $"risk-profile:{Sha256}";
}

/// <summary>
/// A UTC day was sealed: its checks evaluated, signed and chained to the day before. Carries links to the
/// evidence, never the evidence itself.
/// </summary>
/// <param name="Date">The day, <c>yyyy-MM-dd</c>.</param>
/// <param name="Sha256">The digest of the signed statement.</param>
/// <param name="Passed">Checks that passed.</param>
/// <param name="Failed">Checks that failed.</param>
/// <param name="Changed">True when some check's outcome differs from the day before.</param>
/// <param name="FailedChecks">The ids of the failed checks.</param>
public sealed record DaySealed(string Date, string Sha256, int Passed, int Failed, bool Changed, IReadOnlyList<string> FailedChecks) : IIntegrationEvent
{
    public static string EventType => "flock.assurance.day-sealed.v1";

    public string Subject => $"evidence:{Date}";
}
