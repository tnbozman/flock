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

    /// <summary>The group is a portfolio: only applications have releases and SBOMs.</summary>
    public const string NotAnApplication = "assurance.not-an-application";

    /// <summary>
    /// An SBOM flock can't use: not CycloneDX JSON 1.4 to 1.6, no component with a package URL, too large, or a
    /// version or environment missing or not one the application deploys to.
    /// </summary>
    public const string SbomInvalid = "assurance.sbom-invalid";

    /// <summary>
    /// Whoever sent the SBOM may not record releases for this application: a CI job whose repository the
    /// application doesn't list, or a team lead of another team.
    /// </summary>
    public const string SbomForbidden = "assurance.sbom-forbidden";

    /// <summary>The application has no release with that version (flock keeps the current and previous release per environment).</summary>
    public const string ReleaseNotFound = "assurance.release-not-found";

    /// <summary>The advisory feeds didn't answer, so the application's exposure can't be worked out. No answer is never "nothing found".</summary>
    public const string AdvisoriesUnavailable = "assurance.advisories-unavailable";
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

/// <summary>
/// A release of an application was recorded from its SBOM: what was built, and where it's deployed. Carries
/// counts, never the components.
/// </summary>
/// <param name="Key">The application.</param>
/// <param name="Version">The release.</param>
/// <param name="Environment">Where it's deployed, such as <c>production</c>.</param>
/// <param name="Components">Components with a package URL.</param>
/// <param name="RecordedBy">The CI repository or person that sent it.</param>
public sealed record ReleaseRecorded(string Key, string Version, string Environment, int Components, string RecordedBy) : IIntegrationEvent
{
    public static string EventType => "flock.assurance.release-recorded.v1";

    public string Subject => $"group:{Key}";
}

/// <summary>
/// An application's exposure changed: a fix went past its patch window, a release took a fix, a component left,
/// or a check's outcome changed. Raised when it changes, not on every evaluation.
/// </summary>
/// <param name="Key">The application.</param>
/// <param name="Name">Its name.</param>
/// <param name="OwnerTeamId">The owning team, whose leads are told.</param>
/// <param name="Overdue">Fixes now past their window.</param>
/// <param name="Unaccepted">Known vulnerabilities with no fix and no in-date risk acceptance.</param>
/// <param name="NewlyOverdue">What became overdue since the last change, such as <c>pkg:npm/%40types/node@22.1.0 GHSA-… (fixed in 22.2.0)</c>.</param>
/// <param name="Closed">Findings that closed since the last change: a fix deployed, or a component gone.</param>
/// <param name="FailedChecks">The ids of the application checks that fail now.</param>
public sealed record ApplicationExposureChanged(
    string Key,
    string Name,
    Guid? OwnerTeamId,
    int Overdue,
    int Unaccepted,
    IReadOnlyList<string> NewlyOverdue,
    int Closed,
    IReadOnlyList<string> FailedChecks) : IIntegrationEvent
{
    public static string EventType => "flock.assurance.application-exposure-changed.v1";

    public string Subject => $"group:{Key}";
}
