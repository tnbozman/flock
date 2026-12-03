using System.Collections.Concurrent;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Intake.Data;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Intake.Services;

/// <summary>What a person sends to ask for a tree to join the flock.</summary>
/// <param name="Ecosystem">Such as <c>npm</c>.</param>
/// <param name="Project">The project or service that needs it, so reviewers know who is waiting.</param>
/// <param name="Justification">Why it's needed.</param>
/// <param name="Lockfile">The lockfile's content, such as <c>package-lock.json</c>.</param>
public sealed record SubmitRequest(string Ecosystem, string Project, string Justification, string Lockfile);

/// <summary>Requests to bring package versions into the flock.</summary>
public interface IRequestService
{
    Task<Result<RequestDetail>> SubmitAsync(SubmitRequest request, PersonRef requester, CancellationToken cancellationToken);

    Task<RequestDetail?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<RequestSummary>> ListAsync(RequestStatus? status, string? requestedById, CancellationToken cancellationToken);

    Task<Guid?> FindPendingAsync(FindPendingRequest request, CancellationToken cancellationToken);

    Task<Result<RequestDetail>> CloseAsync(CloseRequest request, CancellationToken cancellationToken);

    Task<bool> ReopenAsync(Guid id, CancellationToken cancellationToken);
}

internal sealed partial class RequestService(
    IRequestRepository repository,
    ISender sender,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<RequestService> logger) : IRequestService
{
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
            return new Error(IntakeErrors.InvalidRequest, "The lockfile pins no registry packages, so there is nothing to bring into the flock.");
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
            SubmittedAt = clock.GetUtcNow(),
            Skipped = string.Join('\n', tree.Skipped),
        };
        foreach (var package in tree.Packages)
        {
            var (verdict, integrity, note) = Judge(package, states[(package.Name, package.Version)], upstream.Value!);
            record.Items.Add(new RequestItemRecord
            {
                Id = Guid.NewGuid(),
                RequestId = record.Id,
                Name = package.Name,
                Version = package.Version,
                Integrity = integrity,
                Direct = package.Direct,
                Development = package.Development,
                Verdict = verdict,
                Note = note,
            });
        }

        record.TotalCount = record.Items.Count;
        record.ToReviewCount = record.Items.Count(i => i.Verdict is ItemVerdict.New or ItemVerdict.PreviouslyRejected);
        record.BlockedCount = record.Items.Count(i => i.Verdict is ItemVerdict.Quarantined or ItemVerdict.MissingUpstream or ItemVerdict.HashMismatch);
        record.Status = record.ToReviewCount == 0 && record.BlockedCount == 0 ? RequestStatus.AlreadyInFlock : RequestStatus.Pending;

        await repository.AddAsync(record, cancellationToken);
        LogSubmitted(logger, record.Id, ecosystem, record.TotalCount, record.ToReviewCount, record.BlockedCount, requester.Id);
        if (record.Status == RequestStatus.Pending)
        {
            await events.PublishAsync(EventSource, new RequestSubmitted(record.Id, ecosystem, record.Project, requester.Name, record.ToReviewCount), cancellationToken);
        }

        return ToDetail(record);
    }

    public async Task<RequestDetail?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await repository.GetAsync(id, cancellationToken) is { } record ? ToDetail(record) : null;

    public async Task<IReadOnlyList<RequestSummary>> ListAsync(RequestStatus? status, string? requestedById, CancellationToken cancellationToken) =>
        (await repository.ListAsync(status, requestedById, ListLimit, cancellationToken)).Select(ToSummary).ToList();

    public Task<Guid?> FindPendingAsync(FindPendingRequest request, CancellationToken cancellationToken) =>
        repository.FindPendingAsync(request.Ecosystem.ToLowerInvariant(), request.Name, request.Version, cancellationToken);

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

    private async Task<Result<IReadOnlyDictionary<(string, string), string?>>> UpstreamAsync(
        string ecosystem, IReadOnlyList<LockedVersion> packages, CancellationToken cancellationToken)
    {
        var hashes = new ConcurrentDictionary<(string, string), string?>();
        Error? failure = null;
        await Parallel.ForEachAsync(
            packages.GroupBy(p => p.Name, StringComparer.Ordinal),
            new ParallelOptions { MaxDegreeOfParallelism = UpstreamConcurrency, CancellationToken = cancellationToken },
            async (package, token) =>
            {
                var answer = await sender.SendAsync(new GetUpstreamIntegrities(ecosystem, package.Key, [.. package.Select(p => p.Version)]), token);
                if (!answer.IsSuccess)
                {
                    failure ??= answer.Error;
                    return;
                }

                foreach (var (version, hash) in answer.Value!)
                {
                    hashes[(package.Key, version)] = hash;
                }
            });

        return failure is null ? hashes : failure;
    }

    private static (ItemVerdict Verdict, string? Integrity, string? Note) Judge(
        LockedVersion package, VersionState state, IReadOnlyDictionary<(string, string), string?> upstream)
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

        var published = upstream.GetValueOrDefault((package.Name, package.Version));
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
        new(r.Id, r.Ecosystem, r.Project, r.Justification, r.RequestedById, r.RequestedByName, r.SubmittedAt, r.Status, r.TotalCount, r.ToReviewCount, r.BlockedCount);

    private static RequestDetail ToDetail(RequestRecord r) =>
        new(
            ToSummary(r),
            [.. r.Items
                .OrderBy(i => i.Verdict is ItemVerdict.InFlock)
                .ThenByDescending(i => i.Direct)
                .ThenBy(i => i.Name, StringComparer.Ordinal)
                .ThenBy(i => i.Version, VersionOrder.Instance)
                .Select(i => new RequestItem(i.Name, i.Version, PackageUrl.Create(r.Ecosystem, i.Name, i.Version).ToString(), i.Integrity, i.Direct, i.Development, i.Verdict, i.Note))],
            r.Skipped.Length == 0 ? [] : r.Skipped.Split('\n'),
            r.DecidedById,
            r.DecidedByName,
            r.DecidedAt,
            r.DecisionReason);

    [LoggerMessage(EventId = 5001, Level = LogLevel.Information,
        Message = "Request {RequestId} for {Ecosystem}: {Total} versions, {ToReview} to review, {Blocked} blocked, from {RequestedBy}")]
    private static partial void LogSubmitted(ILogger logger, Guid requestId, string ecosystem, int total, int toReview, int blocked, string requestedBy);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Warning, Message = "Couldn't check a {Ecosystem} request upstream: {Reason}")]
    private static partial void LogUpstreamFailed(ILogger logger, string ecosystem, string reason);
}
