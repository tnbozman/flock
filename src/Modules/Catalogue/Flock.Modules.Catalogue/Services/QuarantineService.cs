using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Catalogue.Services;

/// <summary>
/// The sick pen. Quarantine is instant and needs no review; coming back out needs a cyber lead's
/// risk assessment, and the approval lasts only as long as that assessment.
/// </summary>
public interface IQuarantineService
{
    Task<int> QuarantineAsync(QuarantineVersions request, CancellationToken cancellationToken);

    Task<Result<PackageState>> AcceptRiskAsync(AcceptRisk request, CancellationToken cancellationToken);

    /// <summary>Every version the gate serves right now.</summary>
    Task<IReadOnlyList<PackageKey>> ListApprovedAsync(string? ecosystem, CancellationToken cancellationToken);
}

internal sealed partial class QuarantineService(
    IPackageVersionRepository repository,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<QuarantineService> logger) : IQuarantineService
{
    public async Task<int> QuarantineAsync(QuarantineVersions request, CancellationToken cancellationToken)
    {
        var ecosystem = request.Ecosystem.ToLowerInvariant();
        var now = clock.GetUtcNow();
        var existing = (await repository.FindManyAsync(ecosystem, [.. request.Versions.Select(v => v.Name)], cancellationToken))
            .ToDictionary(r => (r.Name, r.Version));
        var history = new List<VersionHistoryRecord>();
        foreach (var version in request.Versions.DistinctBy(v => (v.Name, v.Version)))
        {
            if (!existing.TryGetValue((version.Name, version.Version), out var record) || record.State != PackageState.Approved)
            {
                continue;
            }

            record.State = PackageState.Quarantined;
            record.Reason = version.Reason;
            record.RiskAcceptedUntil = null;
            record.DecidedById = request.ActorId;
            record.DecidedByName = request.ActorName;
            record.UpdatedAt = now;
            history.Add(History(record, PackageState.Approved, version.Reason, request.ActorId, request.ActorName, now));
        }

        if (history.Count == 0)
        {
            return 0;
        }

        await repository.SaveDecisionAsync([], history, cancellationToken);
        LogQuarantined(logger, history.Count, ecosystem, request.ActorId);
        await events.PublishAsync(DecisionService.EventSource, new PackageVersionsChanged(
            ecosystem, [.. history.Select(h => h.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], "Quarantined", request.ActorName, null), cancellationToken);
        return history.Count;
    }

    public async Task<Result<PackageState>> AcceptRiskAsync(AcceptRisk request, CancellationToken cancellationToken)
    {
        var ecosystem = request.Package.Ecosystem.ToLowerInvariant();
        var record = (await repository.FindManyAsync(ecosystem, [request.Package.Name], cancellationToken))
            .SingleOrDefault(r => r.Version == request.Package.Version);
        if (record?.State is not (PackageState.Quarantined or PackageState.Approved))
        {
            return record?.State ?? PackageState.Unknown;
        }

        if (string.IsNullOrWhiteSpace(record.Integrity))
        {
            return new Error(CatalogueErrors.MissingHash,
                $"{record.Name}@{record.Version} has no approved hash, so it can't come back into the flock. Request it again.");
        }

        var now = clock.GetUtcNow();
        var from = record.State;
        var reason = $"Risk accepted until {request.Until:yyyy-MM-dd}: {request.Reason}";
        record.State = PackageState.Approved;
        record.Reason = reason;
        record.RiskAcceptedUntil = request.Until;
        record.DecidedById = request.ActorId;
        record.DecidedByName = request.ActorName;
        record.UpdatedAt = now;
        await repository.SaveDecisionAsync([], [History(record, from, reason, request.ActorId, request.ActorName, now)], cancellationToken);
        LogRiskAccepted(logger, ecosystem, record.Name, record.Version, request.Until, request.ActorId);
        await events.PublishAsync(DecisionService.EventSource, new PackageVersionsChanged(ecosystem, [record.Name], "RiskAccepted", request.ActorName, null), cancellationToken);
        return PackageState.Approved;
    }

    public async Task<IReadOnlyList<PackageKey>> ListApprovedAsync(string? ecosystem, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return (await repository.ListAllApprovedAsync(ecosystem?.ToLowerInvariant(), cancellationToken))
            .Where(r => r.StateAt(now) == PackageState.Approved)
            .Select(r => new PackageKey(r.Ecosystem, r.Name, r.Version))
            .ToList();
    }

    private static VersionHistoryRecord History(PackageVersionRecord record, PackageState from, string reason, string actorId, string actorName, DateTimeOffset at) =>
        new()
        {
            Id = Guid.NewGuid(),
            Ecosystem = record.Ecosystem,
            Name = record.Name,
            Version = record.Version,
            FromState = from,
            ToState = record.State,
            Integrity = record.Integrity,
            Reason = reason,
            ActorId = actorId,
            ActorName = actorName,
            At = at,
        };

    [LoggerMessage(EventId = 2003, Level = LogLevel.Warning, Message = "Quarantined {Count} {Ecosystem} versions on the word of {Actor}")]
    private static partial void LogQuarantined(ILogger logger, int count, string ecosystem, string actor);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Information, Message = "Risk of {Ecosystem} {Name}@{Version} accepted until {Until} by {Actor}")]
    private static partial void LogRiskAccepted(ILogger logger, string ecosystem, string name, string version, DateTimeOffset until, string actor);
}
