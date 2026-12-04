using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Intake.Contracts;

namespace Flock.Modules.Catalogue.Services;

/// <summary>Answers "where does this package version stand?".</summary>
public interface IPackageStatusService
{
    Task<Result<PackageStatus>> GetStatusAsync(string purl, CancellationToken cancellationToken);

    /// <summary>The versions of a package that may be installed, with their approved hashes.</summary>
    Task<IReadOnlyList<ApprovedVersion>> GetApprovedVersionsAsync(string ecosystem, string name, CancellationToken cancellationToken);

    /// <summary>The state of many versions at once, for checking a whole tree.</summary>
    Task<IReadOnlyList<VersionState>> GetStatesAsync(IReadOnlyList<PackageKey> packages, CancellationToken cancellationToken);
}

internal sealed class PackageStatusService(IPackageVersionRepository repository, ISender sender, TimeProvider clock) : IPackageStatusService
{
    public static readonly Error InvalidPurl = new(CatalogueErrors.InvalidPurl, "The purl must look like pkg:<type>/<name>@<version>.");

    public async Task<Result<PackageStatus>> GetStatusAsync(string purl, CancellationToken cancellationToken)
    {
        if (!PackageUrl.TryParse(purl, out var parsed) || parsed.Version is null)
        {
            return InvalidPurl;
        }

        var now = clock.GetUtcNow();
        var versions = await repository.ListVersionsAsync(parsed.Type, parsed.FullName, cancellationToken);
        var record = versions.SingleOrDefault(v => v.Version == parsed.Version);
        var state = record?.StateAt(now);

        var heldBack = versions
            .Where(v => v.StateAt(now) != PackageState.Approved && VersionOrder.Instance.Compare(v.Version, parsed.Version) > 0)
            .OrderByDescending(v => v.Version, VersionOrder.Instance)
            .Select(v => new HeldBackVersion(v.Version, v.StateAt(now)))
            .ToList();

        var alternatives = new List<string>();
        if (!string.IsNullOrWhiteSpace(record?.Alternative))
        {
            alternatives.Add(record.Alternative);
        }

        if (state != PackageState.Approved)
        {
            alternatives.AddRange(versions
                .Where(v => v.StateAt(now) == PackageState.Approved && v.Integrity is not null)
                .OrderByDescending(v => v.Version, VersionOrder.Instance)
                .Select(v => PackageUrl.Create(parsed.Type, parsed.FullName, v.Version).ToString()));
        }

        Guid? pending = state is null or PackageState.Unknown or PackageState.Rejected
            ? await sender.SendAsync(new FindPendingRequest(parsed.Type, parsed.FullName, parsed.Version), cancellationToken)
            : null;

        var status = record is null
            ? new PackageStatus(parsed.ToString(), PackageState.Unknown, "flock has no record of this version yet.")
            : new PackageStatus(parsed.ToString(), record.StateAt(now), record.ReasonAt(now));

        return status with
        {
            NewerVersionsHeldBack = heldBack,
            Alternatives = alternatives,
            PendingRequestId = pending,
            Decision = record?.DecidedByName is { } by ? new DecisionInfo(by, record.UpdatedAt, record.RequestId) : null,
            RiskAcceptedUntil = state == PackageState.Approved ? record?.RiskAcceptedUntil : null,
            Deprecated = record?.Deprecated,
        };
    }

    public async Task<IReadOnlyList<ApprovedVersion>> GetApprovedVersionsAsync(string ecosystem, string name, CancellationToken cancellationToken) =>
        (await repository.ListApprovedAsync(ecosystem.ToLowerInvariant(), name, cancellationToken))
            .Where(r => r.StateAt(clock.GetUtcNow()) == PackageState.Approved)
            .Select(r => new ApprovedVersion(r.Version, r.Integrity!, r.Files))
            .OrderBy(v => v.Version, StringComparer.Ordinal)
            .ToList();

    public async Task<IReadOnlyList<VersionState>> GetStatesAsync(IReadOnlyList<PackageKey> packages, CancellationToken cancellationToken)
    {
        var states = new List<VersionState>(packages.Count);
        foreach (var ecosystem in packages.GroupBy(p => p.Ecosystem.ToLowerInvariant()))
        {
            var known = (await repository.FindManyAsync(ecosystem.Key, [.. ecosystem.Select(p => p.Name)], cancellationToken))
                .ToDictionary(r => (r.Name, r.Version));
            foreach (var package in ecosystem)
            {
                states.Add(known.TryGetValue((package.Name, package.Version), out var r)
                    ? new VersionState(package, r.StateAt(clock.GetUtcNow()), r.ReasonAt(clock.GetUtcNow()), r.Integrity, r.Alternative) { Deprecated = r.Deprecated }
                    : new VersionState(package, PackageState.Unknown, null, null, null));
            }
        }

        return states;
    }
}
