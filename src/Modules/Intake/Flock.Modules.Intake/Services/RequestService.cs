using System.Collections.Concurrent;
using System.Text.Json;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Intake.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Intake.Services;

/// <summary>What a person sends to ask for a tree to join the flock.</summary>
/// <param name="Ecosystem">Such as <c>npm</c>.</param>
/// <param name="Project">The project or service that needs it, so reviewers know who is waiting.</param>
/// <param name="Justification">Why it's needed.</param>
/// <param name="Lockfile">The lockfile's content, such as <c>package-lock.json</c>.</param>
/// <param name="TeamId">The team it's for. Needed when the person is in more than one team; taken as theirs when they're in one.</param>
public sealed record SubmitRequest(string Ecosystem, string Project, string Justification, string Lockfile, Guid? TeamId = null);

/// <summary>Requests to bring package versions into the flock.</summary>
public interface IRequestService
{
    Task<Result<RequestDetail>> SubmitAsync(SubmitRequest request, PersonRef requester, CancellationToken cancellationToken);

    Task<RequestDetail?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<RequestSummary>> ListAsync(RequestStatus? status, string? requestedById, CancellationToken cancellationToken);

    Task<Guid?> FindPendingAsync(FindPendingRequest request, CancellationToken cancellationToken);

    Task<Result<RequestDetail>> CloseAsync(CloseRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyList<Requester>> FindRequestersAsync(FindRequesters request, CancellationToken cancellationToken);

    Task<bool> ReopenAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>How the projects that asked for a version use it.</summary>
    Task<IReadOnlyList<PackageUsage>> FindUsageAsync(FindUsage request, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProjectPackage>> ListProjectPackagesAsync(ListProjectPackages request, CancellationToken cancellationToken);

    /// <summary>Checks pending requests holding a version again, after a cyber lead accepted its risk.</summary>
    Task<int> ReassessAsync(RiskAccepted accepted, CancellationToken cancellationToken);
}

internal sealed partial class RequestService(
    IRequestRepository repository,
    ISender sender,
    IEventPublisher events,
    TimeProvider clock,
    IOptions<IntakeOptions> options,
    ILogger<RequestService> logger) : IRequestService
{
    private static readonly JsonSerializerOptions EvidenceJson = new(JsonSerializerDefaults.Web);

    public const string EventSource = "/flock/intake";
    public const int MaxLockfileLength = 8 * 1024 * 1024;
    private const int ListLimit = 200;
    private const int UpstreamConcurrency = 8;

    public async Task<Result<RequestDetail>> SubmitAsync(SubmitRequest request, PersonRef requester, CancellationToken cancellationToken)
    {
        if (Validate(request) is { } invalid)
        {
            return invalid;
        }

        var team = await TeamAsync(request.TeamId, requester, cancellationToken);
        if (!team.IsSuccess)
        {
            return team.Error!;
        }

        var ecosystem = request.Ecosystem.Trim().ToLowerInvariant();
        var read = await sender.SendAsync(new ReadLockfile(ecosystem, request.Lockfile), cancellationToken);
        if (!read.IsSuccess)
        {
            return read.Error!.Code == GatewayErrors.UnknownEcosystem
                ? new Error(IntakeErrors.UnknownEcosystem, read.Error.Message)
                : new Error(IntakeErrors.InvalidLockfile, read.Error.Message);
        }

        var tree = read.Value!;
        if (tree.Packages.Count == 0)
        {
            return new Error(IntakeErrors.InvalidRequest, tree.Skipped.Count == 0
                ? "The lockfile pins no registry packages, so there is nothing to bring into the flock."
                : $"The lockfile pins no registry packages flock can bring in, so there is nothing to bring into the flock. {string.Join(" ", tree.Skipped.Take(5))}");
        }

        var states = (await sender.SendAsync(new GetVersionStates([.. tree.Packages.Select(p => new PackageKey(ecosystem, p.Name, p.Version))]), cancellationToken))
            .ToDictionary(s => (s.Package.Name, s.Package.Version));

        // Ask upstream only about versions a reviewer would decide on.
        var undecided = tree.Packages
            .Where(p => states[(p.Name, p.Version)].State is PackageState.Unknown or PackageState.Rejected)
            .ToList();
        var upstream = await UpstreamAsync(ecosystem, undecided, cancellationToken);
        if (!upstream.IsSuccess)
        {
            LogUpstreamFailed(logger, ecosystem, upstream.Error!.Message);
            return new Error(IntakeErrors.UpstreamUnavailable, upstream.Error.Message);
        }

        var record = new RequestRecord
        {
            Id = Guid.NewGuid(),
            Ecosystem = ecosystem,
            Project = request.Project.Trim(),
            Justification = request.Justification.Trim(),
            RequestedById = requester.Id,
            RequestedByName = requester.Name,
            TeamId = team.Value?.Id,
            TeamName = team.Value?.Name,
            SubmittedAt = clock.GetUtcNow(),
            Skipped = string.Join('\n', tree.Skipped),
        };
        foreach (var package in tree.Packages)
        {
            var (verdict, integrity, note) = Judge(package, states[(package.Name, package.Version)], upstream.Value!);
            var files = verdict is ItemVerdict.New or ItemVerdict.PreviouslyRejected ? upstream.Value!.GetValueOrDefault((package.Name, package.Version))?.Files : null;
            record.Items.Add(new RequestItemRecord
            {
                Id = Guid.NewGuid(),
                RequestId = record.Id,
                Name = package.Name,
                Version = package.Version,
                Integrity = integrity,
                Files = files,
                Direct = package.Direct,
                Development = package.Development,
                Verdict = verdict,
                Note = note,
            });
        }

        var vetted = await VetAsync(ecosystem, record.Items, upstream.Value!, cancellationToken);
        if (!vetted.IsSuccess)
        {
            LogUpstreamFailed(logger, ecosystem, vetted.Error!.Message);
            return new Error(IntakeErrors.UpstreamUnavailable, vetted.Error.Message);
        }

        Count(record);
        record.Status = record.ToReviewCount == 0 && record.BlockedCount == 0 ? RequestStatus.AlreadyInFlock : RequestStatus.Pending;

        await repository.AddAsync(record, cancellationToken);
        LogSubmitted(logger, record.Id, ecosystem, record.TotalCount, record.ToReviewCount, record.BlockedCount, record.Tier, requester.Id);
        if (record.Status == RequestStatus.Pending)
        {
            await events.PublishAsync(EventSource,
                new RequestSubmitted(record.Id, ecosystem, record.Project, requester.Name, record.ToReviewCount, record.Tier, record.BlockedCount, record.TeamId)
                {
                    Items = Submitted(record),
                }, cancellationToken);

            // A green tree may have been approved by policy while the event was handled.
            return ToDetail((await repository.GetAsync(record.Id, cancellationToken))!);
        }

        return ToDetail(record);
    }

    public async Task<int> ReassessAsync(RiskAccepted accepted, CancellationToken cancellationToken)
    {
        var ecosystem = accepted.Ecosystem.ToLowerInvariant();
        var requests = await repository.ListPendingWithAsync(ecosystem, accepted.Name, accepted.Version, cancellationToken);
        if (requests.Count == 0)
        {
            return 0;
        }

        var found = await sender.SendAsync(new FindAdvisories(ecosystem, [new AdvisoryQuery(accepted.Name, accepted.Version)]), cancellationToken);
        var state = (await sender.SendAsync(new GetVersionStates([new PackageKey(ecosystem, accepted.Name, accepted.Version)]), cancellationToken)).Single();
        if (!found.IsSuccess)
        {
            // Fail closed: leave the requests as they were. A later assessment or scan checks again.
            LogUpstreamFailed(logger, ecosystem, found.Error!.Message);
            return 0;
        }

        var advisories = found.Value!.Single().Advisories;
        foreach (var request in requests)
        {
            foreach (var item in request.Items.Where(i => i.Name == accepted.Name && i.Version == accepted.Version))
            {
                if (item.Verdict == ItemVerdict.Quarantined && state.State == PackageState.Approved)
                {
                    // The assessment let it back into the flock.
                    (item.Verdict, item.Note) = (ItemVerdict.InFlock, $"Back in the flock: {state.Reason}");
                }
                else if (item.Evidence is not null && Read(item.Evidence) is { } evidence)
                {
                    var updated = TierPolicy.WithAdvisories(evidence, advisories);
                    (item.Tier, item.Evidence) = (updated.Tier, JsonSerializer.Serialize(updated, EvidenceJson));
                }
            }

            Count(request);
        }

        await repository.SaveAsync(cancellationToken);
        foreach (var request in requests)
        {
            LogReassessed(logger, request.Id, request.Tier, request.NeedsAssessmentCount, accepted.AssessmentId);
            await events.PublishAsync(EventSource,
                new RequestReassessed(request.Id, ecosystem, request.Tier, request.NeedsAssessmentCount, request.BlockedCount), cancellationToken);
        }

        return requests.Count;
    }

    /// <summary>
    /// The vet check for every version waiting for a decision: advisories, how it was published, and
    /// its lineage in the flock, weighed into a lane and a tier. Fails closed if advisories can't be checked.
    /// </summary>
    private async Task<Result<int>> VetAsync(
        string ecosystem, List<RequestItemRecord> items, IReadOnlyDictionary<(string, string), UpstreamVersion?> upstream, CancellationToken cancellationToken)
    {
        var reviewable = items.Where(i => i.Verdict is ItemVerdict.New or ItemVerdict.PreviouslyRejected).ToList();
        if (reviewable.Count == 0)
        {
            return 0;
        }

        var found = await sender.SendAsync(new FindAdvisories(ecosystem, [.. reviewable.Select(i => new AdvisoryQuery(i.Name, i.Version))]), cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var advisories = found.Value!.ToDictionary(v => (v.Name, v.Version), v => v.Advisories);
        var lineage = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var name in reviewable.Select(i => i.Name).Distinct(StringComparer.Ordinal))
        {
            lineage[name] = [.. (await sender.SendAsync(new GetApprovedVersions(ecosystem, name), cancellationToken)).Select(v => v.Version)];
        }

        foreach (var item in reviewable)
        {
            var evidence = TierPolicy.Evaluate(
                item.Name, item.Version, upstream[(item.Name, item.Version)]!, advisories.GetValueOrDefault((item.Name, item.Version), []),
                lineage[item.Name], options.Value.TrustedScopes);
            item.Tier = evidence.Tier;
            item.Lane = evidence.Lane;
            item.Evidence = JsonSerializer.Serialize(evidence, EvidenceJson);
        }

        return reviewable.Count;
    }

    private static void Count(RequestRecord record)
    {
        var reviewable = record.Items.Where(i => i.Verdict is ItemVerdict.New or ItemVerdict.PreviouslyRejected).ToList();
        record.TotalCount = record.Items.Count;
        record.ToReviewCount = reviewable.Count;
        record.BlockedCount = record.Items.Count(i => i.Verdict is ItemVerdict.Quarantined or ItemVerdict.MissingUpstream or ItemVerdict.HashMismatch);
        record.Tier = reviewable.Select(i => i.Tier).Where(t => t is not null).DefaultIfEmpty(null).Max();
        record.NeedsAssessmentCount = reviewable.Count(i => i.Tier == Tier.Red);
    }

    /// <summary>The versions to review, with their tiers and signal codes, for the event.</summary>
    private static List<SubmittedItem> Submitted(RequestRecord record) =>
        [.. record.Items
            .Where(i => i.Verdict is ItemVerdict.New or ItemVerdict.PreviouslyRejected && i.Tier is not null)
            .Select(i => new SubmittedItem(i.Name, i.Version, i.Tier!.Value,
                i.Evidence is { } json && Read(json) is { } evidence ? [.. evidence.Signals.Select(s => s.Code).Distinct(StringComparer.Ordinal)] : [],
                i.Direct))];

    private static ItemEvidence? Read(string json) => JsonSerializer.Deserialize<ItemEvidence>(json, EvidenceJson);

    public async Task<RequestDetail?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await repository.GetAsync(id, cancellationToken) is { } record ? ToDetail(record) : null;

    public async Task<IReadOnlyList<RequestSummary>> ListAsync(RequestStatus? status, string? requestedById, CancellationToken cancellationToken) =>
        (await repository.ListAsync(status, requestedById, ListLimit, cancellationToken)).Select(ToSummary).ToList();

    public Task<Guid?> FindPendingAsync(FindPendingRequest request, CancellationToken cancellationToken) =>
        repository.FindPendingAsync(request.Ecosystem.ToLowerInvariant(), request.Name, request.Version, cancellationToken);

    public async Task<IReadOnlyList<Requester>> FindRequestersAsync(FindRequesters request, CancellationToken cancellationToken) =>
        [.. (await repository.ListRequestersAsync(request.Ecosystem.ToLowerInvariant(), request.Name, request.Version, cancellationToken))
            .Select(r => new Requester(r.Id, r.Name, r.Project, r.TeamId))];

    public async Task<Result<RequestDetail>> CloseAsync(CloseRequest request, CancellationToken cancellationToken)
    {
        if (request.Outcome is not (RequestStatus.Approved or RequestStatus.Rejected))
        {
            throw new ArgumentException("A request closes as approved or rejected.", nameof(request));
        }

        if (!await repository.TryCloseAsync(request.Id, request.Outcome, request.DecidedById, request.DecidedByName, request.Reason, clock.GetUtcNow(), cancellationToken))
        {
            return await repository.GetAsync(request.Id, cancellationToken) is null
                ? new Error(IntakeErrors.NotFound, "There is no such request.")
                : new Error(IntakeErrors.NotPending, "This request has already been decided.");
        }

        return ToDetail((await repository.GetAsync(request.Id, cancellationToken))!);
    }

    public Task<bool> ReopenAsync(Guid id, CancellationToken cancellationToken) => repository.ReopenAsync(id, cancellationToken);

    public Task<IReadOnlyList<PackageUsage>> FindUsageAsync(FindUsage request, CancellationToken cancellationToken) =>
        repository.ListUsageAsync(request.Ecosystem.ToLowerInvariant(), request.Name, request.Version, cancellationToken);

    public Task<IReadOnlyList<ProjectPackage>> ListProjectPackagesAsync(ListProjectPackages request, CancellationToken cancellationToken) =>
        repository.ListProjectPackagesAsync(request.Projects, cancellationToken);

    /// <summary>The team a request is for: the one named, which must be the requester's, or their only team.</summary>
    private async Task<Result<TeamRef?>> TeamAsync(Guid? teamId, PersonRef requester, CancellationToken cancellationToken)
    {
        var teams = await sender.SendAsync(new GetTeamsOf(requester.Id), cancellationToken);
        if (teamId is { } id)
        {
            return teams.FirstOrDefault(t => t.Id == id) is { } named
                ? named
                : new Error(IntakeErrors.NotInTeam, "You can only ask for packages for a team you're in.");
        }

        if (teams.Count > 1)
        {
            return new Error(IntakeErrors.TeamRequired, $"You're in {teams.Count} teams; say which one this is for ({string.Join(", ", teams.Select(t => t.Name))}).");
        }

        return Result<TeamRef?>.Success(teams.Count == 1 ? teams[0] : null);
    }

    private static Error? Validate(SubmitRequest request)
    {
        string? problem = null;
        if (string.IsNullOrWhiteSpace(request.Ecosystem))
        {
            problem = "Say which ecosystem the lockfile is for, such as npm.";
        }
        else if (string.IsNullOrWhiteSpace(request.Project) || request.Project.Length > 200)
        {
            problem = "Name the project or service that needs these packages (up to 200 characters).";
        }
        else if (string.IsNullOrWhiteSpace(request.Justification) || request.Justification.Length > 2000)
        {
            problem = "Say why the project needs them (up to 2,000 characters), so a reviewer can decide.";
        }
        else if (string.IsNullOrWhiteSpace(request.Lockfile) || request.Lockfile.Length > MaxLockfileLength)
        {
            problem = "Attach the project's lockfile, such as package-lock.json (up to 8 MB).";
        }

        return problem is null ? null : new Error(IntakeErrors.InvalidRequest, problem);
    }

    private async Task<Result<IReadOnlyDictionary<(string, string), UpstreamVersion?>>> UpstreamAsync(
        string ecosystem, IReadOnlyList<LockedVersion> packages, CancellationToken cancellationToken)
    {
        var described = new ConcurrentDictionary<(string, string), UpstreamVersion?>();
        Error? failure = null;
        await Parallel.ForEachAsync(
            packages.GroupBy(p => p.Name, StringComparer.Ordinal),
            new ParallelOptions { MaxDegreeOfParallelism = UpstreamConcurrency, CancellationToken = cancellationToken },
            async (package, token) =>
            {
                var answer = await sender.SendAsync(new DescribeUpstreamVersions(ecosystem, package.Key, [.. package.Select(p => p.Version)]), token);
                if (!answer.IsSuccess)
                {
                    failure ??= answer.Error;
                    return;
                }

                foreach (var (version, facts) in answer.Value!)
                {
                    described[(package.Key, version)] = facts;
                }
            });

        return failure is null ? described : failure;
    }

    private static (ItemVerdict Verdict, string? Integrity, string? Note) Judge(
        LockedVersion package, VersionState state, IReadOnlyDictionary<(string, string), UpstreamVersion?> upstream)
    {
        switch (state.State)
        {
            case PackageState.Approved:
                var differs = package.Integrity is not null && state.Integrity is not null && package.Integrity != state.Integrity;
                return (ItemVerdict.InFlock, state.Integrity, differs
                    ? "Approved, but at a different hash from the lockfile's. Installs get the approved bytes; regenerate the lockfile."
                    : null);
            case PackageState.Quarantined:
                return (ItemVerdict.Quarantined, state.Integrity, $"Quarantined: {state.Reason} Only a risk assessment can release it.");
            case PackageState.MissingUpstream:
                return (ItemVerdict.MissingUpstream, state.Integrity, $"Gone upstream: {state.Reason}");
        }

        var published = upstream.GetValueOrDefault((package.Name, package.Version))?.Integrity;
        if (published is null)
        {
            return (ItemVerdict.MissingUpstream, package.Integrity, "The upstream registry doesn't have this version (deleted, yanked or never published).");
        }

        if (package.Integrity is not null && package.Integrity != published)
        {
            return (ItemVerdict.HashMismatch, published,
                $"The lockfile records {package.Integrity}, but upstream serves {published}. Regenerate the lockfile from the public registry.");
        }

        var note = package.Integrity is null ? "The lockfile records no usable hash, so flock took upstream's." : null;
        return state.State == PackageState.Rejected
            ? (ItemVerdict.PreviouslyRejected, published, $"Rejected before: {state.Reason}")
            : (ItemVerdict.New, published, note);
    }

    private static RequestSummary ToSummary(RequestRecord r) =>
        new(r.Id, r.Ecosystem, r.Project, r.Justification, r.RequestedById, r.RequestedByName, r.SubmittedAt, r.Status, r.TotalCount, r.ToReviewCount, r.BlockedCount,
            r.Tier, r.NeedsAssessmentCount, r.TeamId, r.TeamName);

    private static RequestDetail ToDetail(RequestRecord r) =>
        new(
            ToSummary(r),
            [.. r.Items
                .OrderBy(i => i.Verdict is ItemVerdict.InFlock)
                .ThenByDescending(i => i.Tier)
                .ThenByDescending(i => i.Direct)
                .ThenBy(i => i.Name, StringComparer.Ordinal)
                .ThenBy(i => i.Version, VersionOrder.Instance)
                .Select(i => new RequestItem(
                    i.Name, i.Version, PackageUrl.Create(r.Ecosystem, i.Name, i.Version).ToString(), i.Integrity, i.Direct, i.Development, i.Verdict, i.Note,
                    i.Evidence is null ? null : Read(i.Evidence), i.Files))],
            r.Skipped.Length == 0 ? [] : r.Skipped.Split('\n'),
            r.DecidedById,
            r.DecidedByName,
            r.DecidedAt,
            r.DecisionReason);

    [LoggerMessage(EventId = 5001, Level = LogLevel.Information,
        Message = "Request {RequestId} for {Ecosystem}: {Total} versions, {ToReview} to review ({Tier}), {Blocked} blocked, from {RequestedBy}")]
    private static partial void LogSubmitted(ILogger logger, Guid requestId, string ecosystem, int total, int toReview, int blocked, Tier? tier, string requestedBy);

    [LoggerMessage(EventId = 5003, Level = LogLevel.Information,
        Message = "Request {RequestId} checked again after assessment {AssessmentId}: now {Tier}, {NeedsAssessment} still need assessing")]
    private static partial void LogReassessed(ILogger logger, Guid requestId, Tier? tier, int needsAssessment, Guid assessmentId);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Warning, Message = "Couldn't check a {Ecosystem} request upstream: {Reason}")]
    private static partial void LogUpstreamFailed(ILogger logger, string ecosystem, string reason);
}
