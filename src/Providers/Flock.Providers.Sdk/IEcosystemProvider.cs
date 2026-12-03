namespace Flock.Providers.Sdk;

/// <summary>
/// Teaches flock's gate one package ecosystem's protocol. A provider parses requests, fetches
/// and filters upstream metadata, and opens upstream artifacts. It never decides what is
/// approved and never stores package bytes: the gate does the deciding and verifies every
/// download against the hash recorded at approval.
/// </summary>
public interface IEcosystemProvider
{
    /// <summary>The package-URL type, such as <c>npm</c>. Also the gate's route: <c>/npm/...</c>.</summary>
    string Ecosystem { get; }

    /// <summary>Works out what a request under <c>/{Ecosystem}/</c> is asking for.</summary>
    PackageRequest Parse(string path);

    /// <summary>
    /// Fetches the package's metadata upstream and returns it showing only versions in
    /// <paramref name="approved"/> whose upstream hash still matches, with artifact links
    /// pointing back through the gate.
    /// </summary>
    /// <exception cref="UpstreamException">The upstream registry failed or doesn't know the package.</exception>
    Task<ProviderMetadata> GetMetadataAsync(
        MetadataRequest request,
        IReadOnlyCollection<ApprovedVersion> approved,
        GatewayContext context,
        CancellationToken cancellationToken);

    /// <summary>Opens the artifact upstream, streaming. The gate verifies its hash while copying.</summary>
    /// <exception cref="UpstreamException">The upstream registry failed or doesn't have the artifact.</exception>
    Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the ecosystem's lockfile (for npm, <c>package-lock.json</c>) into the full tree it pins,
    /// transitive dependencies included. Nothing is fetched.
    /// </summary>
    /// <exception cref="InvalidLockfileException">The content isn't a lockfile this provider reads.</exception>
    Lockfile ReadLockfile(string content);

    /// <summary>
    /// Asks upstream for the hash it publishes for each of <paramref name="versions"/> of one
    /// package. A version upstream doesn't have maps to null. Used at intake, so what a reviewer
    /// approves is what upstream serves, not just what a lockfile claims.
    /// </summary>
    /// <exception cref="UpstreamException">The upstream registry failed, or doesn't know the package at all.</exception>
    Task<IReadOnlyDictionary<string, Integrity?>> GetUpstreamIntegritiesAsync(
        string name,
        IReadOnlyCollection<string> versions,
        CancellationToken cancellationToken);
}

/// <summary>What a request to the gate is for.</summary>
public abstract record PackageRequest;

/// <summary>Metadata for a package, or for one version when <see cref="Version"/> is set.</summary>
public sealed record MetadataRequest(string Name, string? Version = null) : PackageRequest;

/// <summary>A downloadable artifact (tarball, wheel, nupkg, blob) of one version.</summary>
public sealed record ArtifactRequest(string Name, string Version, string FileName) : PackageRequest;

/// <summary>Something the gate doesn't serve, such as search or publishing.</summary>
public sealed record UnsupportedRequest(string Reason) : PackageRequest;

/// <summary>A version approved for the flock, and the hash recorded when it was approved.</summary>
public sealed record ApprovedVersion(string Version, Integrity Integrity);

/// <summary>Where the gate serves this ecosystem, for rewriting artifact links, such as <c>https://flock.example.com/npm/</c>.</summary>
public sealed record GatewayContext(Uri BaseUrl, string? Accept = null);

/// <summary>Filtered metadata, and what the provider noticed while filtering.</summary>
/// <param name="Content">The response body.</param>
/// <param name="ContentType">Its media type.</param>
/// <param name="MissingUpstream">Approved versions the upstream registry no longer lists: lost sheep.</param>
/// <param name="IntegrityMismatches">Approved versions whose upstream hash differs from the approved one. Hidden.</param>
public sealed record ProviderMetadata(
    byte[] Content,
    string ContentType,
    IReadOnlyList<string> MissingUpstream,
    IReadOnlyList<string> IntegrityMismatches);

/// <summary>An artifact being streamed from upstream. Dispose it when done.</summary>
public sealed class UpstreamArtifact(Stream content, long? length, string contentType, IDisposable? owner = null) : IAsyncDisposable
{
    public Stream Content { get; } = content;

    public long? Length { get; } = length;

    public string ContentType { get; } = contentType;

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync();
        owner?.Dispose();
    }
}

/// <summary>How an upstream call failed. The gate never treats any of these as an allow.</summary>
public enum UpstreamFailure
{
    /// <summary>Upstream says the package or version doesn't exist (deleted or yanked).</summary>
    NotFound,

    /// <summary>Upstream errored, timed out or couldn't be reached.</summary>
    Unavailable,

    /// <summary>Upstream answered with something the provider couldn't understand.</summary>
    Invalid,
}

/// <summary>An upstream registry call that didn't produce a usable answer.</summary>
public sealed class UpstreamException : Exception
{
    public UpstreamException(UpstreamFailure failure, string message, Exception? innerException = null)
        : base(message, innerException) => Failure = failure;

    public UpstreamException()
        : this(UpstreamFailure.Unavailable, "The upstream registry failed.")
    {
    }

    public UpstreamException(string message)
        : this(UpstreamFailure.Unavailable, message)
    {
    }

    public UpstreamException(string message, Exception innerException)
        : this(UpstreamFailure.Unavailable, message, innerException)
    {
    }

    public UpstreamFailure Failure { get; }
}
