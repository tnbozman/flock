using Flock.BuildingBlocks.Mediator;

namespace Flock.Modules.Catalogue.Contracts;

/// <summary>Where a package version stands in the flock.</summary>
public enum PackageState
{
    /// <summary>flock has never been asked about this version.</summary>
    Unknown,

    /// <summary>In the flock: developers may install it.</summary>
    Approved,

    /// <summary>In the sick pen: a new advisory affects it until a vet check clears it.</summary>
    Quarantined,

    /// <summary>A lost sheep: deleted or yanked upstream, so it must leave the flock.</summary>
    MissingUpstream,

    /// <summary>Turned away after review.</summary>
    Rejected,
}

/// <summary>The status of one package version, as other modules and the UI see it.</summary>
public sealed record PackageStatus(string Purl, PackageState State, string? Reason);

/// <summary>Asks the Catalogue for a package version's status. Handled inside the Catalogue module.</summary>
public sealed record GetPackageStatus(string Purl) : IRequest<PackageStatus>;

/// <summary>An approved version and the hash (Subresource Integrity form) recorded when it was approved.</summary>
public sealed record ApprovedVersion(string Version, string Integrity);

/// <summary>
/// Asks the Catalogue which versions of a package are in the flock right now. Only approved
/// versions with a recorded hash are returned: quarantined, rejected and lost versions are not.
/// </summary>
public sealed record GetApprovedVersions(string Ecosystem, string Name) : IRequest<IReadOnlyList<ApprovedVersion>>;
