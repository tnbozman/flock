using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;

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
public sealed record PackageStatus(string Purl, PackageState State, string? Reason)
{
    /// <summary>Newer versions flock knows of that may not be installed (quarantined, rejected, lost), newest first.</summary>
    public IReadOnlyList<HeldBackVersion> NewerVersionsHeldBack { get; init; } = [];

    /// <summary>
    /// What to use instead, as package URLs: the alternative a reviewer named when rejecting this
    /// version first, then approved versions of the same package, newest first.
    /// </summary>
    public IReadOnlyList<string> Alternatives { get; init; } = [];

    /// <summary>An open request that would bring this version into the flock, if someone has asked.</summary>
    public Guid? PendingRequestId { get; init; }

    /// <summary>Who last decided this version's state, and when. Null for versions nobody has decided.</summary>
    public DecisionInfo? Decision { get; init; }
}

/// <summary>A newer version that can't be installed, and why.</summary>
public sealed record HeldBackVersion(string Version, PackageState State);

/// <summary>Who decided a version's state, when, and on which request.</summary>
public sealed record DecisionInfo(string By, DateTimeOffset At, Guid? RequestId);

/// <summary>Asks the Catalogue for a package version's status. Handled inside the Catalogue module.</summary>
public sealed record GetPackageStatus(string Purl) : IRequest<PackageStatus>;

/// <summary>An approved version and the hash (Subresource Integrity form) recorded when it was approved.</summary>
public sealed record ApprovedVersion(string Version, string Integrity);

/// <summary>
/// Asks the Catalogue which versions of a package are in the flock right now. Only approved
/// versions with a recorded hash are returned: quarantined, rejected and lost versions are not.
/// </summary>
public sealed record GetApprovedVersions(string Ecosystem, string Name) : IRequest<IReadOnlyList<ApprovedVersion>>;

/// <summary>One exact package version.</summary>
public sealed record PackageKey(string Ecosystem, string Name, string Version);

/// <summary>Where one version stands, for checking a whole tree at once.</summary>
public sealed record VersionState(PackageKey Package, PackageState State, string? Reason, string? Integrity, string? Alternative);

/// <summary>Asks for the state of many versions at once. Versions flock has never seen come back <see cref="PackageState.Unknown"/>.</summary>
public sealed record GetVersionStates(IReadOnlyList<PackageKey> Packages) : IRequest<IReadOnlyList<VersionState>>;

/// <summary>How a reviewer decided.</summary>
public enum DecisionOutcome
{
    Approved,
    Rejected,
}

/// <summary>A version being decided, and the hash it is approved at (Subresource Integrity form).</summary>
public sealed record DecidedVersion(string Name, string Version, string? Integrity);

/// <summary>
/// Records a person's decision on a set of versions of one ecosystem: the whole tree of a request.
/// It is all or nothing: if any version can't take the decision, nothing changes. Approving needs
/// each version's hash, and never releases a quarantined or lost version (that needs a vet check).
/// </summary>
/// <returns>How many versions changed state.</returns>
public sealed record RecordDecision(
    string Ecosystem,
    IReadOnlyList<DecidedVersion> Versions,
    DecisionOutcome Outcome,
    string DecidedById,
    string DecidedByName,
    string Reason,
    string? Alternative,
    Guid? RequestId) : IRequest<Result<int>>;

/// <summary>Stable error codes the Catalogue returns. Documented in <c>docs/errors.md</c>.</summary>
public static class CatalogueErrors
{
    public const string InvalidPurl = "catalogue.invalid-purl";
    public const string MissingHash = "catalogue.missing-hash";
    public const string HashConflict = "catalogue.hash-conflict";
    public const string NeedsVetCheck = "catalogue.needs-vet-check";
}

/// <summary>
/// Versions of some packages changed state: approved, rejected, quarantined or lost. Raised once
/// per decision. The allowlist mirror listens for it.
/// </summary>
public sealed record PackageVersionsChanged(string Ecosystem, IReadOnlyList<string> Names, string Outcome, string DecidedBy, Guid? RequestId) : IIntegrationEvent
{
    public static string EventType => "flock.catalogue.versions-changed.v1";

    public string Subject => RequestId?.ToString() ?? $"{Ecosystem}:{string.Join(',', Names)}";
}
