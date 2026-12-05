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

    /// <summary>
    /// A document that describes the gate itself to package managers, such as NuGet's service index.
    /// It never names or lists a package, so serving it decides nothing. Null when the provider has
    /// no such document; the default has none.
    /// </summary>
    ProviderDocument? GetDocument(DocumentRequest request, GatewayContext context) => null;

    /// <summary>
    /// True when package managers reach this ecosystem through the OCI Distribution API, as container
    /// clients do: they always ask for <c>/v2/...</c> at the registry's root, so the gate also serves the
    /// provider at <c>/v2/{Ecosystem}/</c> and answers in the registry's error format. The default is false.
    /// </summary>
    bool UsesDistributionApi => false;

    /// <summary>
    /// Opens content that is addressed within a package rather than by version, such as an OCI manifest
    /// or layer, but only when it belongs to one of the <paramref name="approved"/> versions. Where the
    /// request names a tag, the provider resolves it upstream and serves it only if it points at approved
    /// content. The default serves nothing: providers whose ecosystem has no such content never get here.
    /// </summary>
    /// <exception cref="UpstreamException">The upstream registry failed or doesn't have the content.</exception>
    Task<ContentAnswer> OpenApprovedContentAsync(ContentRequest request, IReadOnlyCollection<ApprovedVersion> approved, CancellationToken cancellationToken) =>
        Task.FromResult<ContentAnswer>(new ContentRefused($"{Ecosystem} has no content addressed by reference."));

    /// <summary>Opens the artifact upstream, streaming. The gate verifies its hash while copying.</summary>
    /// <exception cref="UpstreamException">The upstream registry failed or doesn't have the artifact.</exception>
    Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Opens an artifact of an approved version, and says which hash its bytes must match. Where a
    /// version is one artifact (npm), that is the hash recorded at approval, which is what this
    /// default does. Where a version is several files (PyPI's sdist and wheels), the approved hash
    /// is a digest of the files' hashes: the provider checks upstream's file list still matches it
    /// and returns the file's own hash from that list, so the bytes are still bound to the approval.
    /// </summary>
    /// <returns>Null when the file isn't one of the files approved for the version.</returns>
    /// <exception cref="UpstreamException">
    /// The upstream registry failed or doesn't have the artifact, or (<see cref="UpstreamFailure.Mismatch"/>)
    /// its files no longer match the approved hash.
    /// </exception>
    async Task<ApprovedArtifact?> OpenApprovedArtifactAsync(ArtifactRequest request, ApprovedVersion approved, CancellationToken cancellationToken) =>
        new(await OpenArtifactAsync(request, cancellationToken).ConfigureAwait(false), approved.Integrity);

    /// <summary>
    /// Opens the archive that holds a version's code (an npm tarball, a Python sdist or wheel, a <c>.nupkg</c>, a
    /// jar), so flock can compare what is inside two versions. flock reads it in memory, verifies it against
    /// <see cref="PackageArchive.Expected"/>, keeps no byte of it, and hands on only a summary. For a version in
    /// the flock, <paramref name="approved"/> is its approval: the provider opens only what was approved, and throws
    /// <see cref="UpstreamFailure.Mismatch"/> when upstream no longer matches it. Null when the ecosystem has no
    /// such archive (container images), which is what this default answers.
    /// </summary>
    /// <exception cref="UpstreamException">The upstream registry failed, doesn't have the version, or no longer matches its approval.</exception>
    Task<PackageArchive?> OpenArchiveAsync(string name, string version, ApprovedVersion? approved, CancellationToken cancellationToken) =>
        Task.FromResult<PackageArchive?>(null);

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

    /// <summary>
    /// Describes versions of one package for the vet check: the hash upstream publishes plus what
    /// upstream says about how each was published. A version upstream doesn't have maps to null.
    /// Providers that know nothing beyond the hash can rely on this default.
    /// </summary>
    /// <exception cref="UpstreamException">The upstream registry failed, or doesn't know the package at all.</exception>
    async Task<IReadOnlyDictionary<string, VersionFacts?>> DescribeVersionsAsync(
        string name,
        IReadOnlyCollection<string> versions,
        CancellationToken cancellationToken)
    {
        var hashes = await GetUpstreamIntegritiesAsync(name, versions, cancellationToken).ConfigureAwait(false);
        return hashes.ToDictionary(h => h.Key, h => h.Value is { } integrity ? new VersionFacts(integrity) : null, StringComparer.Ordinal);
    }
}

/// <summary>
/// What upstream says about one published version: evidence for the vet check, never a decision.
/// Anything the provider can't tell is left null or empty.
/// </summary>
/// <param name="Integrity">The hash upstream publishes for it.</param>
public sealed record VersionFacts(Integrity Integrity)
{
    /// <summary>Who published this version, as the registry names them.</summary>
    public string? Publisher { get; init; }

    /// <summary>The highest earlier version upstream lists, if any.</summary>
    public string? PreviousVersion { get; init; }

    /// <summary>Who published <see cref="PreviousVersion"/>.</summary>
    public string? PreviousPublisher { get; init; }

    /// <summary>True when someone other than the previous version's publisher published this one.</summary>
    public bool PublisherChanged =>
        Publisher is not null && PreviousPublisher is not null && !string.Equals(Publisher, PreviousPublisher, StringComparison.OrdinalIgnoreCase);

    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>Scripts that run when the package is installed, such as <c>postinstall: node install.js</c>.</summary>
    public IReadOnlyList<string> InstallScripts { get; init; } = [];

    /// <summary>True when the registry holds a signed build provenance attestation for it.</summary>
    public bool HasProvenance { get; init; }

    /// <summary>A popular package whose name this one is a slip away from, a sign of typosquatting.</summary>
    public string? ResemblesPopular { get; init; }

    /// <summary>
    /// For a version that is several files and has no strong hash upstream (Maven), the files flock hashed
    /// itself. <see cref="Integrity"/> is then this manifest's <see cref="FileManifest.Digest"/>, and the
    /// manifest is kept with the approval so each file's download can be verified on its own.
    /// </summary>
    public FileManifest? Files { get; init; }
}

/// <summary>What a request to the gate is for.</summary>
public abstract record PackageRequest;

/// <summary>Metadata for a package, or for one version when <see cref="Version"/> is set.</summary>
public sealed record MetadataRequest(string Name, string? Version = null) : PackageRequest
{
    /// <summary>
    /// Set when the client asks for a checksum of the metadata rather than the metadata itself, such as
    /// <c>sha1</c> for Maven's <c>maven-metadata.xml.sha1</c>. The provider answers the checksum of the
    /// filtered metadata it would serve.
    /// </summary>
    public string? Checksum { get; init; }
}

/// <summary>A downloadable artifact (tarball, wheel, nupkg, jar, blob) of one version, or a checksum file the provider writes for one.</summary>
public sealed record ArtifactRequest(string Name, string Version, string FileName) : PackageRequest;

/// <summary>What a <see cref="ContentRequest"/> asks for.</summary>
public enum ContentKind
{
    /// <summary>A document describing an artifact or a set of them, such as an OCI image manifest or index.</summary>
    Manifest,

    /// <summary>Opaque bytes addressed by their own digest, such as an image layer or config.</summary>
    Blob,
}

/// <summary>
/// Content addressed within a package rather than by version: an OCI manifest or blob, by its own
/// digest or (for a manifest) by a tag. Whether it may be served depends on which approved version it
/// belongs to, which only the provider can work out.
/// </summary>
/// <param name="Name">The package, such as <c>docker.io/library/alpine</c>.</param>
/// <param name="Reference">A digest such as <c>sha256:...</c>, or a tag.</param>
/// <param name="Kind">Manifest or blob.</param>
public sealed record ContentRequest(string Name, string Reference, ContentKind Kind) : PackageRequest;

/// <summary>What a provider found for a <see cref="ContentRequest"/>.</summary>
public abstract record ContentAnswer;

/// <summary>
/// Content that belongs to an approved version, being streamed from upstream, and the hash its bytes
/// must match (for content addressed by digest, the digest itself).
/// </summary>
/// <param name="Artifact">The upstream bytes.</param>
/// <param name="Expected">What they must hash to.</param>
/// <param name="Version">The approved version it belongs to.</param>
public sealed record ApprovedContent(UpstreamArtifact Artifact, Integrity Expected, string Version) : ContentAnswer;

/// <summary>Content that belongs to no approved version. Nothing is served.</summary>
/// <param name="Reason">Why, in a sentence a developer can act on.</param>
/// <param name="Version">The version the request resolved to, when the provider knows (a tag's digest), so the gate can say where it stands.</param>
public sealed record ContentRefused(string Reason, string? Version = null) : ContentAnswer;

/// <summary>
/// A document about the gate itself (NuGet's <c>v3/index.json</c>), answered by the provider
/// without asking upstream and without naming any package.
/// </summary>
public sealed record DocumentRequest(string Name) : PackageRequest;

/// <summary>A document the provider wrote about the gate, and its media type.</summary>
public sealed record ProviderDocument(byte[] Content, string ContentType);

/// <summary>Something the gate doesn't serve, such as search or publishing.</summary>
public sealed record UnsupportedRequest(string Reason) : PackageRequest;

/// <summary>A version approved for the flock, and the hash recorded when it was approved.</summary>
public sealed record ApprovedVersion(string Version, Integrity Integrity)
{
    /// <summary>
    /// The stored <see cref="FileManifest.Text"/> for a version approved file by file (Maven), or null.
    /// Read it with <see cref="FileManifest.TryRead"/>, which refuses a manifest that doesn't hash to
    /// <see cref="Integrity"/>.
    /// </summary>
    public string? Files { get; init; }
}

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
    IReadOnlyList<string> IntegrityMismatches)
{
    /// <summary>
    /// Approved versions upstream marks as deprecated or no longer maintained, with what it says, such as npm's
    /// <c>deprecated</c> message or a PyPI project status. Evidence that a version is unsupported, never a decision:
    /// the gate still serves them. Empty when the ecosystem doesn't publish deprecation, or nothing is deprecated.
    /// </summary>
    public IReadOnlyDictionary<string, string> Deprecated { get; init; } = new Dictionary<string, string>();
}

/// <summary>An artifact being streamed from upstream. Dispose it when done.</summary>
public sealed class UpstreamArtifact(Stream content, long? length, string contentType, IDisposable? owner = null) : IAsyncDisposable
{
    public Stream Content { get; } = content;

    public long? Length { get; } = length;

    public string ContentType { get; } = contentType;

    /// <summary>Response headers the ecosystem's clients rely on, such as OCI's <c>Docker-Content-Digest</c>.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync();
        owner?.Dispose();
    }
}

/// <summary>How a <see cref="PackageArchive"/> is packed.</summary>
public enum ArchiveFormat
{
    /// <summary>A gzipped tar, such as an npm tarball or a Python sdist.</summary>
    TarGzip,

    /// <summary>A zip, such as a wheel, a <c>.nupkg</c> or a jar.</summary>
    Zip,
}

/// <summary>
/// The archive holding a version's code, being streamed from upstream.
/// </summary>
/// <param name="Artifact">The upstream bytes.</param>
/// <param name="FileName">The archive's file name, such as <c>left-pad-1.3.0.tgz</c>.</param>
/// <param name="Format">How it is packed.</param>
/// <param name="Expected">
/// The hash its bytes must match: for an approved version, the one recorded at approval (or, for a version of
/// several files, this file's hash bound to it); otherwise the one upstream publishes.
/// </param>
public sealed record PackageArchive(UpstreamArtifact Artifact, string FileName, ArchiveFormat Format, Integrity Expected);

/// <summary>An artifact being streamed from upstream, and the hash its bytes must match.</summary>
public sealed record ApprovedArtifact(UpstreamArtifact Artifact, Integrity Expected);

/// <summary>How an upstream call failed. The gate never treats any of these as an allow.</summary>
public enum UpstreamFailure
{
    /// <summary>Upstream says the package or version doesn't exist (deleted or yanked).</summary>
    NotFound,

    /// <summary>Upstream errored, timed out or couldn't be reached.</summary>
    Unavailable,

    /// <summary>Upstream answered with something the provider couldn't understand.</summary>
    Invalid,

    /// <summary>What upstream publishes for an approved version no longer matches the hash recorded at approval.</summary>
    Mismatch,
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
