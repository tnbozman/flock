using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;
using Flock.Modules.Review.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Review.Services;

/// <summary>Settings under <c>Review</c>.</summary>
public sealed class ReviewOptions
{
    public const string Section = "Review";

    /// <summary>
    /// Lets a reviewer approve a request they made themselves. Off by default, so every approval has
    /// two people behind it; a team of one can turn it on.
    /// </summary>
    public bool AllowSelfApproval { get; set; }

    /// <summary>
    /// Approves a green tree as soon as it's submitted or cleared: every version in the same lineage
    /// or a trusted scope, with no advisory left unaccepted and nothing else to look at. On by default;
    /// turn it off to have a team lead approve every tree.
    /// </summary>
    public bool AutoApproveGreen { get; set; } = true;
}

/// <summary>Stable error codes Review returns. Documented in <c>docs/errors.md</c>.</summary>
public static class ReviewErrors
{
    public const string NotFound = "review.not-found";
    public const string NotPending = "review.not-pending";
    public const string OwnRequest = "review.own-request";
    public const string TreeBlocked = "review.tree-blocked";
    public const string ReasonRequired = "review.reason-required";
    public const string InvalidAlternative = "review.invalid-alternative";
    public const string NeedsAssessment = "review.needs-assessment";
    public const string NotGreen = "review.not-green";
    public const string NotYourTeam = "review.not-your-team";
}

/// <summary>The review queue and the decisions on it.</summary>
public interface IReviewService
{
    Task<IReadOnlyList<RequestSummary>> QueueAsync(CancellationToken cancellationToken);

    Task<Result<RequestDetail>> ApproveAsync(Guid requestId, string? reason, PersonRef reviewer, CancellationToken cancellationToken);

    Task<Result<RequestDetail>> RejectAsync(Guid requestId, string? reason, string? alternative, PersonRef reviewer, CancellationToken cancellationToken);

    /// <summary>
    /// Approves a green, unblocked tree under the auto-approval policy. Anything else is left for a
    /// person, and the answer says why (<see cref="ReviewErrors.NotGreen"/>).
    /// </summary>
    Task<Result<RequestDetail>> ApproveByPolicyAsync(Guid requestId, CancellationToken cancellationToken);
}

internal sealed partial class ReviewService(
    ISender sender,
    IDecisionRepository decisions,
    IReviewSettingsService settings,
    IEventPublisher events,
    TimeProvider clock,
    IOptions<ReviewOptions> options,
    ILogger<ReviewService> logger) : IReviewService
{
    public const string EventSource = "/flock/review";

    /// <summary>Who decisions made by the auto-approval policy are recorded under.</summary>
    public static readonly PersonRef Policy = new("flock:policy", "flock policy (green tier)");

    public async Task<IReadOnlyList<RequestSummary>> QueueAsync(CancellationToken cancellationToken) =>
        (await sender.SendAsync(new ListRequests(RequestStatus.Pending), cancellationToken))
            .OrderBy(r => r.BlockedCount > 0)
            .ThenBy(r => r.SubmittedAt)
            .ToList();

    public Task<Result<RequestDetail>> ApproveAsync(Guid requestId, string? reason, PersonRef reviewer, CancellationToken cancellationToken) =>
        DecideAsync(requestId, DecisionOutcome.Approved, string.IsNullOrWhiteSpace(reason) ? "Approved in review." : reason.Trim(), null, reviewer, cancellationToken);

    public Task<Result<RequestDetail>> RejectAsync(Guid requestId, string? reason, string? alternative, PersonRef reviewer, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Task.FromResult<Result<RequestDetail>>(new Error(ReviewErrors.ReasonRequired, "Say why it's rejected, so the requester knows what to do next."));
        }

        alternative = string.IsNullOrWhiteSpace(alternative) ? null : alternative.Trim();
        if (alternative is not null && (!PackageUrl.TryParse(alternative, out var purl) || purl.Version is null))
        {
            return Task.FromResult<Result<RequestDetail>>(new Error(ReviewErrors.InvalidAlternative,
                "Name the alternative as a package URL with a version, such as pkg:npm/recharts@2.15.1."));
        }

        return DecideAsync(requestId, DecisionOutcome.Rejected, reason.Trim(), alternative, reviewer, cancellationToken);
    }

    public async Task<Result<RequestDetail>> ApproveByPolicyAsync(Guid requestId, CancellationToken cancellationToken)
    {
        if (!(await settings.GetAsync(cancellationToken)).AutoApproveGreen)
        {
            return new Error(ReviewErrors.NotGreen, "Auto-approval is off, so a team lead decides every tree.");
        }

        var request = await sender.SendAsync(new GetRequest(requestId), cancellationToken);
        if (request?.Summary is not { Status: RequestStatus.Pending, Tier: Tier.Green, BlockedCount: 0, NeedsAssessmentCount: 0, ToReviewCount: > 0 })
        {
            return new Error(ReviewErrors.NotGreen, "Only a pending, green, unblocked tree is approved by policy.");
        }

        LogAutoApproving(logger, requestId);
        return await DecideAsync(requestId, DecisionOutcome.Approved,
            "Green tier: every version is in the same lineage or a trusted scope, with no advisory or other signal for a person to look at.",
            null, Policy, cancellationToken);
    }

    private async Task<Result<RequestDetail>> DecideAsync(
        Guid requestId, DecisionOutcome outcome, string reason, string? alternative, PersonRef reviewer, CancellationToken cancellationToken)
    {
        var request = await sender.SendAsync(new GetRequest(requestId), cancellationToken);
        if (request is null)
        {
            return new Error(ReviewErrors.NotFound, "There is no such request.");
        }

        if (request.Summary.Status != RequestStatus.Pending)
        {
            return new Error(ReviewErrors.NotPending, "This request has already been decided.");
        }

        if (request.Summary.RequestedById == reviewer.Id && !options.Value.AllowSelfApproval && reviewer != Policy)
        {
            LogOwnRequest(logger, reviewer.Id, requestId);
            return new Error(ReviewErrors.OwnRequest, "You asked for this one, so another reviewer has to decide it.");
        }

        // A request for a team is decided by that team's leads.
        if (request.Summary.TeamId is { } team && reviewer != Policy
            && !(await sender.SendAsync(new GetTeamsOf(reviewer.Id), cancellationToken)).Any(t => t.Id == team))
        {
            LogNotYourTeam(logger, reviewer.Id, requestId);
            return new Error(ReviewErrors.NotYourTeam, $"This request is for {request.Summary.TeamName}; one of that team's leads decides it.");
        }

        if (outcome == DecisionOutcome.Approved && request.Summary.BlockedCount > 0)
        {
            return new Error(ReviewErrors.TreeBlocked,
                "Part of this tree is quarantined, gone upstream or has a hash upstream doesn't serve, so the tree can't be installed. Reject it with what to use instead.");
        }

        if (outcome == DecisionOutcome.Approved && request.Summary.NeedsAssessmentCount > 0)
        {
            return new Error(ReviewErrors.NeedsAssessment,
                $"{request.Summary.NeedsAssessmentCount} version(s) in this tree have a severe advisory. A cyber lead must record a risk assessment before it can be approved, or reject it with an alternative.");
        }

        var closed = await sender.SendAsync(
            new CloseRequest(requestId, outcome == DecisionOutcome.Approved ? RequestStatus.Approved : RequestStatus.Rejected, reviewer.Id, reviewer.Name, reason),
            cancellationToken);
        if (!closed.IsSuccess)
        {
            return new Error(ReviewErrors.NotPending, closed.Error!.Message);
        }

        var versions = request.Items
            .Where(i => i.Verdict is ItemVerdict.New or ItemVerdict.PreviouslyRejected)
            .Select(i => new DecidedVersion(i.Name, i.Version, i.Integrity, RiskAcceptedUntil(i), i.Files))
            .ToList();

        Result<int> recorded;
        try
        {
            recorded = await sender.SendAsync(
                new RecordDecision(request.Summary.Ecosystem, versions, outcome, reviewer.Id, reviewer.Name, reason, alternative, requestId),
                cancellationToken);
        }
        catch
        {
            await sender.SendAsync(new ReopenRequest(requestId), CancellationToken.None);
            throw;
        }

        if (!recorded.IsSuccess)
        {
            // The fold refused: nothing changed there, so the request goes back to the queue.
            await sender.SendAsync(new ReopenRequest(requestId), CancellationToken.None);
            LogRefused(logger, requestId, recorded.Error!.Code);
            return recorded.Error;
        }

        await decisions.AddAsync(new DecisionRecord
        {
            Id = Guid.NewGuid(),
            RequestId = requestId,
            Outcome = outcome.ToString(),
            ReviewerId = reviewer.Id,
            ReviewerName = reviewer.Name,
            Reason = reason,
            Alternative = alternative,
            ChangedCount = recorded.Value,
            At = clock.GetUtcNow(),
        }, cancellationToken);
        LogDecided(logger, requestId, outcome, recorded.Value, reviewer.Id);

        if (outcome == DecisionOutcome.Approved)
        {
            await events.PublishAsync(EventSource, new TreeApproved(requestId, request.Summary.Ecosystem, recorded.Value, reviewer.Name) { ByPolicy = reviewer == Policy }, cancellationToken);
        }
        else
        {
            await events.PublishAsync(EventSource, new TreeRejected(requestId, request.Summary.Ecosystem, reason, alternative, reviewer.Name), cancellationToken);
        }

        return closed.Value!;
    }

    /// <summary>When the risk a cyber lead accepted on this version's severe advisories runs out; the fold enforces it.</summary>
    private static DateTimeOffset? RiskAcceptedUntil(RequestItem item) =>
        item.Evidence?.Advisories.Where(a => a.Severe && a.AcceptedUntil is not null).Select(a => a.AcceptedUntil).Min();

    [LoggerMessage(EventId = 6010, Level = LogLevel.Information, Message = "{ReviewerId} can't decide request {RequestId}: it is for a team they aren't in")]
    private static partial void LogNotYourTeam(ILogger logger, string reviewerId, Guid requestId);

    [LoggerMessage(EventId = 6004, Level = LogLevel.Information, Message = "Request {RequestId} is green: approving it under the auto-approval policy")]
    private static partial void LogAutoApproving(ILogger logger, Guid requestId);

    [LoggerMessage(EventId = 6001, Level = LogLevel.Information, Message = "Request {RequestId} {Outcome} by {Reviewer}: {Count} versions changed")]
    private static partial void LogDecided(ILogger logger, Guid requestId, DecisionOutcome outcome, int count, string reviewer);

    [LoggerMessage(EventId = 6002, Level = LogLevel.Warning, Message = "{Reviewer} tried to decide their own request {RequestId}")]
    private static partial void LogOwnRequest(ILogger logger, string reviewer, Guid requestId);

    [LoggerMessage(EventId = 6003, Level = LogLevel.Warning, Message = "The fold refused the decision on request {RequestId} ({Code}); it is back in the queue")]
    private static partial void LogRefused(ILogger logger, Guid requestId, string code);
}
