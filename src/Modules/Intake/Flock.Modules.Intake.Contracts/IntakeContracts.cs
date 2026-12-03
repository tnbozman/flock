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

/// <summary>A request in a list.</summary>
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
    int BlockedCount);

/// <summary>One version in a requested tree.</summary>
public sealed record RequestItem(
    string Name,
    string Version,
    string Purl,
    string? Integrity,
    bool Direct,
    bool Development,
    ItemVerdict Verdict,
    string? Note);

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

/// <summary>
/// Closes a pending request with a reviewer's outcome. Fails with <see cref="IntakeErrors.NotPending"/>
/// when someone else decided it first, so a request is decided exactly once.
/// </summary>
public sealed record CloseRequest(Guid Id, RequestStatus Outcome, string DecidedById, string DecidedByName, string Reason)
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
}

/// <summary>Someone asked for a tree to join the flock. Raised only when there is something to review.</summary>
public sealed record RequestSubmitted(Guid RequestId, string Ecosystem, string Project, string RequestedBy, int ToReviewCount) : IIntegrationEvent
{
    public static string EventType => "flock.intake.request-submitted.v1";

    public string Subject => RequestId.ToString();
}
