using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Catalogue.Services;

/// <summary>Records reviewers' decisions in the fold, with an audit row for every change.</summary>
public interface IDecisionService
{
    Task<Result<int>> RecordAsync(RecordDecision decision, CancellationToken cancellationToken);
}

internal sealed partial class DecisionService(
    IPackageVersionRepository repository,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<DecisionService> logger) : IDecisionService
{
    public const string EventSource = "/flock/catalogue";

    public async Task<Result<int>> RecordAsync(RecordDecision decision, CancellationToken cancellationToken)
    {
        var ecosystem = decision.Ecosystem.ToLowerInvariant();
        var approving = decision.Outcome == DecisionOutcome.Approved;
        var target = approving ? PackageState.Approved : PackageState.Rejected;
        var existing = (await repository.FindManyAsync(ecosystem, [.. decision.Versions.Select(v => v.Name)], cancellationToken))
            .ToDictionary(r => (r.Name, r.Version));
        var now = clock.GetUtcNow();

        // Check every version first: a tree is decided whole, or not at all.
        foreach (var version in decision.Versions)
        {
            existing.TryGetValue((version.Name, version.Version), out var record);
            if (Refuse(version, record, approving) is { } error)
            {
                LogRefused(logger, ecosystem, version.Name, version.Version, error.Code);
                return error;
            }
        }

        var added = new List<PackageVersionRecord>();
        var history = new List<VersionHistoryRecord>();
        foreach (var version in decision.Versions.DistinctBy(v => (v.Name, v.Version)))
        {
            existing.TryGetValue((version.Name, version.Version), out var record);
            if (record?.State == PackageState.Approved)
            {
                // Already in the flock: approving again is a no-op, and a tree's rejection never removes it.
                continue;
            }

            var from = record?.State ?? PackageState.Unknown;
            if (record is null)
            {
                record = new PackageVersionRecord { Id = Guid.NewGuid(), Ecosystem = ecosystem, Name = version.Name, Version = version.Version };
                added.Add(record);
            }

            record.State = target;
            record.Reason = decision.Reason;
            record.Files = approving || record.Integrity is null ? version.Files : record.Files;
            record.Integrity = approving ? version.Integrity : record.Integrity ?? version.Integrity;
            record.Alternative = approving ? null : decision.Alternative;
            record.RiskAcceptedUntil = approving ? version.RiskAcceptedUntil : null;
            record.DecidedById = decision.DecidedById;
            record.DecidedByName = decision.DecidedByName;
            record.RequestId = decision.RequestId;
            record.UpdatedAt = now;
            history.Add(new VersionHistoryRecord
            {
                Id = Guid.NewGuid(),
                Ecosystem = ecosystem,
                Name = version.Name,
                Version = version.Version,
                FromState = from,
                ToState = target,
                Integrity = record.Integrity,
                Reason = decision.Reason,
                Alternative = record.Alternative,
                ActorId = decision.DecidedById,
                ActorName = decision.DecidedByName,
                RequestId = decision.RequestId,
                At = now,
            });
        }

        if (history.Count == 0)
        {
            return 0;
        }

        await repository.SaveDecisionAsync(added, history, cancellationToken);
        LogDecided(logger, decision.Outcome, history.Count, ecosystem, decision.DecidedById, decision.RequestId);

        var names = history.Select(h => h.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        await events.PublishAsync(EventSource, new PackageVersionsChanged(ecosystem, names, decision.Outcome.ToString(), decision.DecidedByName, decision.RequestId), cancellationToken);
        return history.Count;
    }

    private static Error? Refuse(DecidedVersion version, PackageVersionRecord? record, bool approving)
    {
        var what = $"{version.Name}@{version.Version}";
        if (record?.State is PackageState.Quarantined or PackageState.MissingUpstream && approving)
        {
            return new Error(CatalogueErrors.NeedsVetCheck,
                $"{what} is {(record.State == PackageState.Quarantined ? "quarantined" : "missing upstream")}. A request can't release it; only a risk assessment can.");
        }

        if (!approving)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(version.Integrity))
        {
            return new Error(CatalogueErrors.MissingHash, $"{what} has no hash to approve it at, so the gate couldn't verify its downloads.");
        }

        if (record is { State: PackageState.Approved, Integrity: { } approved } && !string.Equals(approved, version.Integrity, StringComparison.Ordinal))
        {
            return new Error(CatalogueErrors.HashConflict, $"{what} is already approved at a different hash. An approved hash is never replaced.");
        }

        return null;
    }

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "{Outcome} {Count} {Ecosystem} versions by {DecidedBy} on request {RequestId}")]
    private static partial void LogDecided(ILogger logger, DecisionOutcome outcome, int count, string ecosystem, string decidedBy, Guid? requestId);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning, Message = "Refused a decision on {Ecosystem} {Name}@{Version}: {Code}")]
    private static partial void LogRefused(ILogger logger, string ecosystem, string name, string version, string code);
}
