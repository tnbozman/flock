using Flock.BuildingBlocks.Events;

namespace Flock.Modules.Gateway.Contracts;

/// <summary>
/// A lost sheep: an approved version the upstream registry no longer has. It can't be patched,
/// so it has to leave the flock. Raised when the gate notices; the nightly head count also looks.
/// </summary>
public sealed record UpstreamMissing(string Purl) : IIntegrationEvent
{
    public static string EventType => "flock.gateway.upstream-missing.v1";

    public string Subject => Purl;

    /// <summary>What noticed: <c>the gate</c> while serving, or <c>the nightly head count</c>.</summary>
    public string NoticedBy { get; init; } = "the gate";
}

/// <summary>
/// Upstream bytes or metadata didn't match the hash recorded at approval. The gate refused to
/// serve them. This is how tampering upstream shows up.
/// </summary>
/// <param name="Purl">The package version.</param>
/// <param name="Expected">The approved hash.</param>
/// <param name="Where"><c>metadata</c> when upstream now advertises another hash, <c>download</c> when the bytes differ.</param>
public sealed record IntegrityMismatch(string Purl, string Expected, string Where) : IIntegrationEvent
{
    public static string EventType => "flock.gateway.integrity-mismatch.v1";

    public string Subject => Purl;
}
