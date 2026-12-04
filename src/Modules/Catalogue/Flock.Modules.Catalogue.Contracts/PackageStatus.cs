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

    /// <summary>
    /// When a cyber lead's risk assessment lets this version in despite an advisory, the date it
    /// runs out. After it, the version is quarantined again until someone assesses it afresh.
    /// </summary>
    public DateTimeOffset? RiskAcceptedUntil { get; init; }

    /// <summary>
    /// What upstream says when its maintainers deprecated this version (npm's message, a PyPI project status), as the
    /// last head count found. A deprecated version is still served; applications that ship it are flagged.
    /// </summary>
    public string? Deprecated { get; init; }
}

/// <summary>A newer version that can't be installed, and why.</summary>
public sealed record HeldBackVersion(string Version, PackageState State);

/// <summary>Who decided a version's state, when, and on which request.</summary>
public sealed record DecisionInfo(string By, DateTimeOffset At, Guid? RequestId);

/// <summary>Asks the Catalogue for a package version's status. Handled inside the Catalogue module.</summary>
public sealed record GetPackageStatus(string Purl) : IRequest<PackageStatus>;

/// <summary>
/// An approved version and the hash (Subresource Integrity form) recorded when it was approved, with the file
/// manifest it is the hash of for versions approved file by file (Maven).
/// </summary>
public sealed record ApprovedVersion(string Version, string Integrity, string? Files = null);

/// <summary>
/// Asks the Catalogue which versions of a package are in the flock right now. Only approved
/// versions with a recorded hash are returned: quarantined, rejected and lost versions are not.
/// </summary>
public sealed record GetApprovedVersions(string Ecosystem, string Name) : IRequest<IReadOnlyList<ApprovedVersion>>;

/// <summary>One exact package version.</summary>
public sealed record PackageKey(string Ecosystem, string Name, string Version);

/// <summary>Where one version stands, for checking a whole tree at once.</summary>
public sealed record VersionState(PackageKey Package, PackageState State, string? Reason, string? Integrity, string? Alternative)
{
    /// <summary>What upstream says when it deprecates this version, such as npm's message. Null when it doesn't.</summary>
    public string? Deprecated { get; init; }
}

/// <summary>Asks for the state of many versions at once. Versions flock has never seen come back <see cref="PackageState.Unknown"/>.</summary>
public sealed record GetVersionStates(IReadOnlyList<PackageKey> Packages) : IRequest<IReadOnlyList<VersionState>>;

/// <summary>How a reviewer decided.</summary>
public enum DecisionOutcome
{
    Approved,
    Rejected,
}

/// <summary>
/// A version being decided, and the hash it is approved at (Subresource Integrity form). When a
/// risk assessment let it through, <paramref name="RiskAcceptedUntil"/> is when that runs out. For a version of several
/// files (Maven), <paramref name="Files"/> is the manifest <paramref name="Integrity"/> is the sha256 of.
/// </summary>
public sealed record DecidedVersion(string Name, string Version, string? Integrity, DateTimeOffset? RiskAcceptedUntil = null, string? Files = null);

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

/// <summary>Every version in the flock right now (approved, with a hash, risk not expired), optionally of one ecosystem.</summary>
public sealed record ListApprovedPackages(string? Ecosystem) : IRequest<IReadOnlyList<PackageKey>>;

/// <summary>Every quarantined version, so the watch can look for releases that fix them.</summary>
public sealed record ListQuarantinedPackages : IRequest<IReadOnlyList<PackageKey>>;

/// <summary>A version to take out of the flock at once, and why.</summary>
public sealed record VersionToQuarantine(string Name, string Version, string Reason);

/// <summary>
/// Moves approved versions into quarantine at once. Tightening needs no review: only approved
/// versions move, everything else is left alone. Raised by the Advisories module.
/// </summary>
/// <returns>How many versions moved.</returns>
public sealed record QuarantineVersions(string Ecosystem, IReadOnlyList<VersionToQuarantine> Versions, string ActorId, string ActorName) : IRequest<int>;

/// <summary>
/// Records that a cyber lead accepted a version's risk until <paramref name="Until"/>. A quarantined
/// version goes back into the flock at its approved hash; an approved one keeps its place with the
/// new date. Versions not yet in the flock are left alone (their request carries the assessment).
/// </summary>
/// <returns>The version's state afterwards.</returns>
public sealed record AcceptRisk(PackageKey Package, DateTimeOffset Until, string ActorId, string ActorName, string Reason) : IRequest<Result<PackageState>>;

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

    /// <summary>The exact versions that changed, as package URLs.</summary>
    public IReadOnlyList<string> Purls { get; init; } = [];
}

/// <summary>A package the head count heard back from upstream about.</summary>
public sealed record CheckedPackage(string Ecosystem, string Name);

/// <summary>An approved version upstream deprecates, and what upstream says about it.</summary>
public sealed record DeprecatedVersion(PackageKey Package, string Message);

/// <summary>
/// What the head count learned about deprecation. For each package in <paramref name="Checked"/>, the versions in
/// <paramref name="Deprecated"/> are deprecated and every other version is not (upstream can lift a deprecation).
/// Packages upstream didn't answer for are left as they were. Returns how many versions were newly deprecated.
/// </summary>
public sealed record RecordDeprecations(IReadOnlyList<CheckedPackage> Checked, IReadOnlyList<DeprecatedVersion> Deprecated) : IRequest<int>;

/// <summary>
/// Upstream deprecated a version in the flock: its maintainers no longer recommend it. It's still served; the
/// applications that ship it fail <c>supplychain.app.no_unsupported_components</c>.
/// </summary>
public sealed record VersionDeprecated(string Purl, string Message) : IIntegrationEvent
{
    public static string EventType => "flock.catalogue.version-deprecated.v1";

    public string Subject => Purl;
}

/// <summary>
/// Claims a scheduled job for this replica for <paramref name="For"/>, or renews this replica's claim,
/// so that a job of a module with no schema of its own (the Gateway's nightly head count) runs on one
/// replica at a time. True when this replica holds it now. The lease lives in the catalogue schema.
/// </summary>
public sealed record ClaimJob(string Job, TimeSpan For) : IRequest<bool>;

/// <summary>
/// Keeps the last result of a scheduled job of a module with no schema of its own (the Gateway's head
/// count), replacing the one before, so every replica answers with the same result.
/// </summary>
public sealed record SaveJobResult(string Job, string Result) : IRequest<bool>;

/// <summary>The last result saved for <paramref name="Job"/>, or null when there is none.</summary>
public sealed record GetJobResult(string Job) : IRequest<string?>;
