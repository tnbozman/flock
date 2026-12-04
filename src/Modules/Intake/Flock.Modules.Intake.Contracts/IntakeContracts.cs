using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;

namespace Flock.Modules.Intake.Contracts;

/// <summary>Where a request stands.</summary>
public enum RequestStatus
{
    /// <summary>Waiting for a reviewer.</summary>
    Pending,

    /// <summary>A reviewer approved the whole tree.</summary>
    Approved,

    /// <summary>A reviewer turned the tree away.</summary>
    Rejected,

    /// <summary>Everything in it was already in the flock, so there was nothing to review.</summary>
    AlreadyInFlock,
}

/// <summary>What intake found for one version in a requested tree.</summary>
public enum ItemVerdict
{
    /// <summary>Already approved: nothing to decide.</summary>
    InFlock,

    /// <summary>Not in the flock yet, and upstream serves the hash the lockfile records. Needs a decision.</summary>
    New,

    /// <summary>Rejected before. Approving it again is a new decision.</summary>
    PreviouslyRejected,

    /// <summary>Quarantined: only a vet check can release it, not a request.</summary>
    Quarantined,

    /// <summary>Upstream doesn't have it (deleted or yanked). It can't join the flock.</summary>
    MissingUpstream,

    /// <summary>Upstream publishes a different hash from the lockfile's. It can't be approved.</summary>
    HashMismatch,
}

/// <summary>
/// How much attention a version needs. Green joins on its own (auto-approved); amber needs a team
/// lead; red needs a cyber lead's risk assessment before anyone can approve it.
/// </summary>
public enum Tier
{
    Green,
    Amber,
    Red,
}

/// <summary>Which way a version arrives, and so how closely it's looked at.</summary>
public enum Lane
{
    /// <summary>Another version of the package is in the flock, same major version, same publisher.</summary>
    SameLineage,

    /// <summary>The package is in a scope the organisation trusts (<c>Intake:TrustedScopes</c>), such as its own.</summary>
    TrustedScope,

    /// <summary>No version of the package is in the flock yet.</summary>
    NewPackage,

    /// <summary>A new major version, or a new publisher, of a package in the flock.</summary>
    MajorOrPublisherChange,
}

/// <summary>
/// One piece of evidence about a version, and the tier it points to on its own. <c>Code</c> is
/// stable and machine-readable, such as <c>install-scripts</c> or <c>advisory.severe</c>.
/// </summary>
public sealed record Signal(string Code, Tier Level, string Message);

/// <summary>An advisory affecting a requested version, as the vet check saw it.</summary>
public sealed record ItemAdvisory(
    string Id,
    string Summary,
    string Severity,
    bool Malicious,
    bool KnownExploited,
    double? Epss,
    IReadOnlyList<string> FixedIn,
    string Url,
    bool Severe,
    string? AcceptedBy,
    DateTimeOffset? AcceptedUntil)
{
    /// <summary>For an image, the packages inside it the advisory affects, such as <c>libssl3 3.0.2 (fixed in 3.0.15)</c>.</summary>
    public IReadOnlyList<string> In { get; init; } = [];
}

/// <summary>Everything the vet check found about a version waiting for a decision.</summary>
public sealed record ItemEvidence(
    Tier Tier,
    Lane Lane,
    IReadOnlyList<Signal> Signals,
    IReadOnlyList<ItemAdvisory> Advisories,
    string? Publisher,
    string? PreviousVersion,
    string? PreviousPublisher,
    DateTimeOffset? PublishedAt,
    bool HasProvenance,
    IReadOnlyList<string> InstallScripts,
    string? ResemblesPopular);

/// <summary>
/// A request in a list. <c>Tier</c> is the highest tier among the versions waiting for a decision
/// (null when none are); <c>NeedsAssessmentCount</c> counts red versions, which a cyber lead must
/// assess before the tree can be approved.
/// </summary>
public sealed record RequestSummary(
    Guid Id,
    string Ecosystem,
    string Project,
    string Justification,
    string RequestedById,
    string RequestedByName,
    DateTimeOffset SubmittedAt,
    RequestStatus Status,
    int TotalCount,
    int ToReviewCount,
    int BlockedCount,
    Tier? Tier = null,
    int NeedsAssessmentCount = 0,
    Guid? TeamId = null,
    string? TeamName = null);

/// <summary>
/// One version in a requested tree. <c>Evidence</c> is what the vet check found, for versions waiting for a decision.
/// <c>Files</c> lists the files flock hashed for a version of several files (Maven): the files it is approved with.
/// </summary>
public sealed record RequestItem(
    string Name,
    string Version,
    string Purl,
    string? Integrity,
    bool Direct,
    bool Development,
    ItemVerdict Verdict,
    string? Note,
    ItemEvidence? Evidence = null,
    string? Files = null);

/// <summary>A request with its whole tree and, once decided, the decision.</summary>
public sealed record RequestDetail(
    RequestSummary Summary,
    IReadOnlyList<RequestItem> Items,
    IReadOnlyList<string> Skipped,
    string? DecidedById,
    string? DecidedByName,
    DateTimeOffset? DecidedAt,
    string? DecisionReason);

/// <summary>Fetches one request, or null.</summary>
public sealed record GetRequest(Guid Id) : IRequest<RequestDetail?>;

/// <summary>Lists requests, newest first, optionally only those in one state.</summary>
public sealed record ListRequests(RequestStatus? Status) : IRequest<IReadOnlyList<RequestSummary>>;

/// <summary>Finds the oldest pending request that includes this version for review, if any.</summary>
public sealed record FindPendingRequest(string Ecosystem, string Name, string Version) : IRequest<Guid?>;

/// <summary>Someone who asked for a version, on which project, and for which team (if any).</summary>
public sealed record Requester(string Id, string Name, string Project, Guid? TeamId = null);

/// <summary>
/// Who asked for this version on a request that brought it into the flock (or is still waiting):
/// the people to tell when it is quarantined or lost, and the teams they asked for.
/// </summary>
public sealed record FindRequesters(string Ecosystem, string Name, string Version) : IRequest<IReadOnlyList<Requester>>;

/// <summary>How one project uses a version, as its request's lockfile said.</summary>
public sealed record PackageUsage(string Project, string? TeamName, bool Direct, bool Development);

/// <summary>
/// How the projects that asked for this version use it (direct or transitive, shipped or development
/// only), from every request that wasn't rejected. Empty when no request includes it.
/// </summary>
public sealed record FindUsage(string Ecosystem, string Name, string Version) : IRequest<IReadOnlyList<PackageUsage>>;

/// <summary>A package version a project ships, from its latest lockfile that wasn't turned away.</summary>
public sealed record ProjectPackage(string Project, string Ecosystem, string Name, string Version, bool Direct);

/// <summary>
/// What these projects ship: for each project and ecosystem, the shipped (not development-only) versions of
/// its latest request that wasn't rejected. It's the lockfile as flock last saw it, not a build's SBOM.
/// </summary>
public sealed record ListProjectPackages(IReadOnlyList<string> Projects) : IRequest<IReadOnlyList<ProjectPackage>>;

/// <summary>
/// Closes a pending request with a reviewer's outcome. Fails with <see cref="IntakeErrors.NotPending"/>
/// when someone else decided it first, so a request is decided exactly once.
/// </summary>
public sealed record CloseRequest(Guid Id, RequestStatus Outcome, string DecidedById, string DecidedByName, string Reason)
    : IRequest<Result<RequestDetail>>;

/// <summary>
/// Asks for a lockfile's whole tree to join the flock, exactly as <c>POST /api/v1/requests</c> does, as the person
/// or team <paramref name="RequesterId"/> (<c>provider:subject</c>). For the MCP server's <c>request_packages</c> tool.
/// </summary>
/// <param name="Ecosystem">npm, pypi, nuget, maven or oci.</param>
/// <param name="Project">The project it's for.</param>
/// <param name="Justification">Why it's needed.</param>
/// <param name="Lockfile">The lockfile's contents.</param>
/// <param name="TeamId">The team it's for, when the requester is in more than one.</param>
/// <param name="RequesterId">Who asks.</param>
/// <param name="RequesterName">Their name, as flock shows it.</param>
public sealed record SubmitPackageRequest(string Ecosystem, string Project, string Justification, string Lockfile, Guid? TeamId, string RequesterId, string RequesterName)
    : IRequest<Result<RequestDetail>>;

/// <summary>Puts a request back in the queue after its decision couldn't be recorded.</summary>
public sealed record ReopenRequest(Guid Id) : IRequest<bool>;

/// <summary>Stable error codes Intake returns. Documented in <c>docs/errors.md</c>.</summary>
public static class IntakeErrors
{
    public const string InvalidRequest = "intake.invalid-request";
    public const string InvalidLockfile = "intake.invalid-lockfile";
    public const string UnknownEcosystem = "intake.unknown-ecosystem";
    public const string UpstreamUnavailable = "intake.upstream-unavailable";
    public const string NotFound = "intake.not-found";
    public const string NotPending = "intake.not-pending";
    public const string NotInTeam = "intake.not-in-team";
    public const string TeamRequired = "intake.team-required";
}

/// <summary>
/// Someone asked for a tree to join the flock. Raised only when there is something to review.
/// <c>Tier</c> is the highest tier among the versions to review; Review auto-approves a green tree.
/// </summary>
public sealed record RequestSubmitted(Guid RequestId, string Ecosystem, string Project, string RequestedBy, int ToReviewCount, Tier? Tier = null, int BlockedCount = 0, Guid? TeamId = null)
    : IIntegrationEvent
{
    public static string EventType => "flock.intake.request-submitted.v1";

    public string Subject => RequestId.ToString();

    /// <summary>
    /// The versions to review, with the tier and signal codes the vet check gave each. Insights replays
    /// proposed review rules against them. Empty from senders before sprint 10.
    /// </summary>
    public IReadOnlyList<SubmittedItem> Items { get; init; } = [];
}

/// <summary>One version on a request that needs a decision, as the vet check saw it on arrival.</summary>
/// <param name="Name">The package's name.</param>
/// <param name="Version">The version.</param>
/// <param name="Tier">The tier the vet check gave it.</param>
/// <param name="Signals">The codes of the signals behind the tier, such as <c>install-scripts</c> or <c>advisory.severe</c>.</param>
/// <param name="Direct">Whether the project asked for it, rather than one of its dependencies.</param>
public sealed record SubmittedItem(string Name, string Version, Tier Tier, IReadOnlyList<string> Signals, bool Direct);

/// <summary>
/// A pending request was checked again, after a cyber lead's risk assessment or a quarantine
/// release, and may have changed tier. Review auto-approves it if it is now green and unblocked.
/// </summary>
public sealed record RequestReassessed(Guid RequestId, string Ecosystem, Tier? Tier, int NeedsAssessmentCount, int BlockedCount) : IIntegrationEvent
{
    public static string EventType => "flock.intake.request-reassessed.v1";

    public string Subject => RequestId.ToString();
}
