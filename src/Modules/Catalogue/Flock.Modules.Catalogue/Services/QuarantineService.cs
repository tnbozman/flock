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

    /// <summary>
    /// Takes a version deleted or yanked upstream out of the flock at once: a lost sheep. Only
    /// approved and quarantined versions move; anything else is left alone.
    /// </summary>
    /// <returns>True when the version moved.</returns>
    Task<bool> MarkLostAsync(PackageKey package, string noticedBy, CancellationToken cancellationToken);

    /// <summary>
    /// Records which versions upstream deprecates, as a head count found. A deprecated version stays in the flock:
    /// deprecation is a warning from its maintainers, not a withdrawal. Returns how many were newly deprecated.
    /// </summary>
    Task<int> RecordDeprecationsAsync(RecordDeprecations request, CancellationToken cancellationToken);

    /// <summary>Every version the gate serves right now.</summary>
    Task<IReadOnlyList<PackageKey>> ListApprovedAsync(string? ecosystem, CancellationToken cancellationToken);

    /// <summary>Every version in quarantine now, including approved ones whose accepted risk has run out.</summary>
    Task<IReadOnlyList<PackageKey>> ListQuarantinedAsync(CancellationToken cancellationToken);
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
            ecosystem, [.. history.Select(h => h.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], "Quarantined", request.ActorName, null)
        {
            Purls = [.. history.Select(h => Purl(h.Ecosystem, h.Name, h.Version))],
        }, cancellationToken);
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
        await events.PublishAsync(DecisionService.EventSource, new PackageVersionsChanged(ecosystem, [record.Name], "RiskAccepted", request.ActorName, null)
        {
            Purls = [Purl(ecosystem, record.Name, record.Version)],
        }, cancellationToken);
        return PackageState.Approved;
    }

    public async Task<bool> MarkLostAsync(PackageKey package, string noticedBy, CancellationToken cancellationToken)
    {
        var ecosystem = package.Ecosystem.ToLowerInvariant();
        var record = (await repository.FindManyAsync(ecosystem, [package.Name], cancellationToken))
            .SingleOrDefault(r => r.Version == package.Version);
        if (record?.State is not (PackageState.Approved or PackageState.Quarantined))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var from = record.State;
        var reason = $"Deleted or yanked upstream, noticed by {noticedBy} on {now:yyyy-MM-dd}. flock keeps no copies, so it has left the flock.";
        record.State = PackageState.MissingUpstream;
        record.Reason = reason;
        record.RiskAcceptedUntil = null;
        record.DecidedById = LostSheepActorId;
        record.DecidedByName = $"flock ({noticedBy})";
        record.UpdatedAt = now;
        await repository.SaveDecisionAsync([], [History(record, from, reason, LostSheepActorId, record.DecidedByName, now)], cancellationToken);
        var purl = Purl(ecosystem, record.Name, record.Version);
        LogLost(logger, purl, noticedBy);
        await events.PublishAsync(DecisionService.EventSource, new PackageVersionsChanged(ecosystem, [record.Name], "MissingUpstream", record.DecidedByName, null)
        {
            Purls = [purl],
        }, cancellationToken);
        return true;
    }

    public async Task<int> RecordDeprecationsAsync(RecordDeprecations request, CancellationToken cancellationToken)
    {
        var deprecated = request.Deprecated.ToDictionary(
            d => (Ecosystem: d.Package.Ecosystem.ToLowerInvariant(), d.Package.Name, d.Package.Version),
            d => d.Message.Length > 1024 ? d.Message[..1024] : d.Message);
        var newly = new List<(string Purl, string Message)>();
        var lifted = 0;
        foreach (var ecosystem in request.Checked.GroupBy(c => c.Ecosystem.ToLowerInvariant()))
        {
            var changed = false;
            foreach (var record in await repository.FindManyAsync(ecosystem.Key, [.. ecosystem.Select(c => c.Name).Distinct(StringComparer.Ordinal)], cancellationToken))
            {
                var message = deprecated.GetValueOrDefault((ecosystem.Key, record.Name, record.Version));
                if (string.Equals(message, record.Deprecated, StringComparison.Ordinal))
                {
                    continue;
                }

                if (message is not null && record.Deprecated is null)
                {
                    newly.Add((Purl(ecosystem.Key, record.Name, record.Version), message));
                }
                else if (message is null)
                {
                    lifted++;
                }

                record.Deprecated = message;
                changed = true;
            }

            if (changed)
            {
                await repository.SaveDecisionAsync([], [], cancellationToken);
            }
        }

        foreach (var (purl, message) in newly)
        {
            await events.PublishAsync(DecisionService.EventSource, new VersionDeprecated(purl, message), cancellationToken);
        }

        if (newly.Count > 0 || lifted > 0)
        {
            LogDeprecations(logger, newly.Count, lifted);
        }

        return newly.Count;
    }

    /// <summary>Who takes a lost sheep out of the flock: flock itself, on what upstream says.</summary>
    public const string LostSheepActorId = "flock:lost-sheep";

    private static string Purl(string ecosystem, string name, string version) =>
        Flock.BuildingBlocks.Packages.PackageUrl.Create(ecosystem, name, version).ToString();

    public async Task<IReadOnlyList<PackageKey>> ListApprovedAsync(string? ecosystem, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return (await repository.ListAllApprovedAsync(ecosystem?.ToLowerInvariant(), cancellationToken))
            .Where(r => r.StateAt(now) == PackageState.Approved)
            .Select(r => new PackageKey(r.Ecosystem, r.Name, r.Version))
            .ToList();
    }

    public async Task<IReadOnlyList<PackageKey>> ListQuarantinedAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return (await repository.ListQuarantinedOrApprovedAsync(cancellationToken))
            .Where(r => r.StateAt(now) == PackageState.Quarantined)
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

    [LoggerMessage(EventId = 2006, Level = LogLevel.Information, Message = "Head count: {Deprecated} versions newly deprecated upstream, {Lifted} deprecations lifted")]
    private static partial void LogDeprecations(ILogger logger, int deprecated, int lifted);

    [LoggerMessage(EventId = 2005, Level = LogLevel.Warning, Message = "Lost sheep {Purl} left the flock, noticed by {NoticedBy}")]
    private static partial void LogLost(ILogger logger, string purl, string noticedBy);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Information, Message = "Risk of {Ecosystem} {Name}@{Version} accepted until {Until} by {Actor}")]
    private static partial void LogRiskAccepted(ILogger logger, string ecosystem, string name, string version, DateTimeOffset until, string actor);
}
