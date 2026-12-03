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

/// <summary>Stable error codes the Gateway's requests return. Documented in <c>docs/errors.md</c>.</summary>
public static class GatewayErrors
{
    public const string UnknownEcosystem = "gateway.unknown-ecosystem";
    public const string InvalidLockfile = "gateway.invalid-lockfile";
    public const string UpstreamUnavailable = "gateway.upstream-unavailable";
}
