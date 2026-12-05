using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;

namespace Flock.Modules.Gateway.Contracts;

/// <summary>One package version a lockfile pins. <see cref="Integrity"/> is in Subresource Integrity form.</summary>
public sealed record LockedVersion(string Name, string Version, string? Integrity, bool Direct, bool Development);

/// <summary>The full tree a lockfile pins, and the entries that can't come through flock.</summary>
public sealed record LockfileTree(IReadOnlyList<LockedVersion> Packages, IReadOnlyList<string> Skipped);

/// <summary>
/// Asks the gate's provider for <paramref name="Ecosystem"/> to read a lockfile. Providers are
/// reachable only through the Gateway, so other modules ask it rather than parse lockfiles themselves.
/// </summary>
public sealed record ReadLockfile(string Ecosystem, string Content) : IRequest<Result<LockfileTree>>;

/// <summary>
/// Asks upstream, through the gate's provider, for the hash it publishes for each version of one
/// package. A version upstream doesn't have (or a package it doesn't know) maps to null.
/// </summary>
public sealed record GetUpstreamIntegrities(string Ecosystem, string Name, IReadOnlyList<string> Versions)
    : IRequest<Result<IReadOnlyDictionary<string, string?>>>;

/// <summary>
/// What upstream says about one published version, for the vet check. See <c>VersionFacts</c> in the provider SDK.
/// <paramref name="Files"/> is the file manifest flock hashed for a version of several files (Maven), whose sha256 is
/// <paramref name="Integrity"/>; it is kept with the approval so each file can be verified.
/// </summary>
public sealed record UpstreamVersion(
    string Integrity,
    string? Publisher,
    string? PreviousVersion,
    string? PreviousPublisher,
    bool PublisherChanged,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<string> InstallScripts,
    bool HasProvenance,
    string? ResemblesPopular,
    string? Files = null);

/// <summary>
/// Asks upstream, through the gate's provider, to describe versions of one package: the hash it
/// publishes and how each was published. A version upstream doesn't have (or a package it doesn't
/// know) maps to null. Upstream failures are errors, never an empty answer.
/// </summary>
public sealed record DescribeUpstreamVersions(string Ecosystem, string Name, IReadOnlyList<string> Versions)
    : IRequest<Result<IReadOnlyDictionary<string, UpstreamVersion?>>>;

/// <summary>The ecosystems the gate has a provider for, such as <c>npm</c>.</summary>
public sealed record GetEcosystems : IRequest<IReadOnlyList<string>>;

/// <summary>
/// Asks the gate to compare what is inside two versions of one package: which files were added, removed or changed,
/// and what the newer one does that the older one didn't (install scripts, network endpoints, spawning processes,
/// native binaries, text that addresses an AI). The archives are read in memory, verified against their hashes and
/// dropped; the answer holds paths, sizes and short findings, never file contents. Evidence for a person, never a
/// decision.
/// </summary>
/// <param name="Ecosystem">npm, pypi, nuget or maven. Container images aren't compared here.</param>
/// <param name="Name">The package.</param>
/// <param name="To">The version to look at, usually the one waiting for review.</param>
/// <param name="From">The version to compare it with. Null means the release upstream lists before <paramref name="To"/>.</param>
public sealed record CompareVersions(string Ecosystem, string Name, string To, string? From = null) : IRequest<Result<VersionComparison>>;

/// <summary>One archive the gate read for a comparison.</summary>
/// <param name="Purl">The version.</param>
/// <param name="FileName">The archive, such as <c>left-pad-1.3.0.tgz</c>.</param>
/// <param name="Integrity">The hash its bytes matched.</param>
/// <param name="Approved">True when the version is in the flock, so the archive was held to the hash approved for it.</param>
/// <param name="Files">How many files it holds.</param>
/// <param name="Bytes">Their total size, unpacked.</param>
public sealed record ArchiveSummary(string Purl, string FileName, string Integrity, bool Approved, int Files, long Bytes);

/// <summary>A file added, removed or changed between the versions. Sizes are null where the file doesn't exist.</summary>
public sealed record FileChange(string Path, long? Before, long? After);

/// <summary>
/// Something the newer version does that the older one didn't, found by plain pattern matching (no AI).
/// <paramref name="Code"/> is stable (<c>docs/content-diff.md</c>); <paramref name="Detail"/> is short (a host name,
/// a script line, a matched call), never a passage of the file.
/// </summary>
public sealed record ContentFinding(string Code, string Path, string Detail);

/// <summary>What changed inside a package between two versions.</summary>
public sealed record VersionComparison(
    ArchiveSummary From,
    ArchiveSummary To,
    int Unchanged,
    IReadOnlyList<FileChange> Added,
    IReadOnlyList<FileChange> Removed,
    IReadOnlyList<FileChange> Changed,
    IReadOnlyList<ContentFinding> Findings)
{
    /// <summary>How many files were added, removed and changed, when the lists above stop short.</summary>
    public int AddedCount { get; init; }

    public int RemovedCount { get; init; }

    public int ChangedCount { get; init; }
}

/// <summary>Stable error codes the Gateway's requests return. Documented in <c>docs/errors.md</c>.</summary>
public static class GatewayErrors
{
    public const string UnknownEcosystem = "gateway.unknown-ecosystem";
    public const string InvalidLockfile = "gateway.invalid-lockfile";
    public const string UpstreamUnavailable = "gateway.upstream-unavailable";

    /// <summary>The version can't be compared: the ecosystem has no archives, or upstream has no such version or no code for it.</summary>
    public const string NotComparable = "gateway.not-comparable";

    /// <summary>An archive is bigger, or holds more files, than flock reads for a comparison.</summary>
    public const string ArchiveTooLarge = "gateway.archive-too-large";

    /// <summary>An archive's bytes didn't match its hash, or upstream no longer matches the approval. Nothing was compared.</summary>
    public const string ArchiveMismatch = "gateway.archive-mismatch";

    /// <summary>An archive couldn't be read as the gzipped tar or zip it should be.</summary>
    public const string InvalidArchive = "gateway.invalid-archive";
}
