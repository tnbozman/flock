using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;

namespace Flock.Modules.Catalogue.Services;

/// <summary>One version in the fold, as the Packages screen lists it.</summary>
public sealed record PackageVersionView(
    string Ecosystem,
    string Name,
    string Version,
    PackageState State,
    string? Reason,
    string? Alternative,
    string? DecidedBy,
    DateTimeOffset UpdatedAt,
    Guid? RequestId,
    DateTimeOffset? RiskAcceptedUntil = null);

/// <summary>One row of a package's audit log.</summary>
public sealed record HistoryEntry(
    string Version,
    PackageState From,
    PackageState To,
    string Reason,
    string? Alternative,
    string By,
    DateTimeOffset At,
    Guid? RequestId);

/// <summary>Browsing the fold and its audit log.</summary>
public interface IPackagesService
{
    Task<IReadOnlyList<PackageVersionView>> SearchAsync(string? ecosystem, string? text, PackageState? state, CancellationToken cancellationToken);

    Task<IReadOnlyList<HistoryEntry>> HistoryAsync(string ecosystem, string name, CancellationToken cancellationToken);
}

internal sealed class PackagesService(IPackageVersionRepository repository, TimeProvider clock) : IPackagesService
{
    public const int Limit = 500;

    public async Task<IReadOnlyList<PackageVersionView>> SearchAsync(string? ecosystem, string? text, PackageState? state, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return (await repository.SearchAsync(ecosystem?.ToLowerInvariant(), text, state, Limit, cancellationToken))
            .Where(r => state is null || r.StateAt(now) == state)
            .Select(r => new PackageVersionView(
                r.Ecosystem, r.Name, r.Version, r.StateAt(now), r.ReasonAt(now), r.Alternative, r.DecidedByName, r.UpdatedAt, r.RequestId,
                r.StateAt(now) == PackageState.Approved ? r.RiskAcceptedUntil : null))
            .ToList();
    }

    public async Task<IReadOnlyList<HistoryEntry>> HistoryAsync(string ecosystem, string name, CancellationToken cancellationToken) =>
        (await repository.ListHistoryAsync(ecosystem.ToLowerInvariant(), name, cancellationToken))
            .Select(h => new HistoryEntry(h.Version, h.FromState, h.ToState, h.Reason, h.Alternative, h.ActorName, h.At, h.RequestId))
            .ToList();
}
