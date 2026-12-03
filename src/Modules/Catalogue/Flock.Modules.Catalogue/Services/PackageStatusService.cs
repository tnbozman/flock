using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;

namespace Flock.Modules.Catalogue.Services;

/// <summary>Answers "where does this package version stand?".</summary>
public interface IPackageStatusService
{
    Task<Result<PackageStatus>> GetStatusAsync(string purl, CancellationToken cancellationToken);

    /// <summary>The versions of a package that may be installed, with their approved hashes.</summary>
    Task<IReadOnlyList<ApprovedVersion>> GetApprovedVersionsAsync(string ecosystem, string name, CancellationToken cancellationToken);
}

internal sealed class PackageStatusService(IPackageVersionRepository repository) : IPackageStatusService
{
    public static readonly Error InvalidPurl = new("catalogue.invalid-purl", "The purl must look like pkg:<type>/<name>@<version>.");

    public async Task<Result<PackageStatus>> GetStatusAsync(string purl, CancellationToken cancellationToken)
    {
        if (!PackageUrl.TryParse(purl, out var parsed) || parsed.Version is null)
        {
            return InvalidPurl;
        }

        var record = await repository.FindAsync(parsed.Type, parsed.FullName, parsed.Version, cancellationToken);
        return record is null
            ? new PackageStatus(parsed.ToString(), PackageState.Unknown, "flock has no record of this version yet.")
            : new PackageStatus(parsed.ToString(), record.State, record.Reason);
    }

    public async Task<IReadOnlyList<ApprovedVersion>> GetApprovedVersionsAsync(string ecosystem, string name, CancellationToken cancellationToken) =>
        (await repository.ListApprovedAsync(ecosystem.ToLowerInvariant(), name, cancellationToken))
            .Select(r => new ApprovedVersion(r.Version, r.Integrity!))
            .OrderBy(v => v.Version, StringComparer.Ordinal)
            .ToList();
}
