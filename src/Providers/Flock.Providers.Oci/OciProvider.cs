using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Flock.Providers.Oci;

/// <summary>An upstream registry flock reads images from, and credentials for it when it needs them.</summary>
public sealed class OciRegistry
{
    /// <summary>Where its Distribution API lives, such as <c>https://registry-1.docker.io</c>.</summary>
    public Uri? Url { get; set; }

    /// <summary>For private registries, or to lift Docker Hub's anonymous rate limit.</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }
}

/// <summary>Settings under <c>Providers:oci</c>.</summary>
public sealed class OciProviderOptions
{
    public const string Section = "Providers:oci";

    /// <summary>
    /// The registries flock reads from, by the name images use for them (the first part of an image
    /// name, such as <c>docker.io</c>). An image from any other registry can't be requested or pulled.
    /// </summary>
    public Dictionary<string, OciRegistry> Registries { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["docker.io"] = new() { Url = new("https://registry-1.docker.io") },
        ["ghcr.io"] = new() { Url = new("https://ghcr.io") },
        ["quay.io"] = new() { Url = new("https://quay.io") },
        ["mcr.microsoft.com"] = new() { Url = new("https://mcr.microsoft.com") },
        ["registry.k8s.io"] = new() { Url = new("https://registry.k8s.io") },
        ["gcr.io"] = new() { Url = new("https://gcr.io") },
        ["public.ecr.aws"] = new() { Url = new("https://public.ecr.aws") },
    };

    /// <summary>How long to wait for upstream before answering 502.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The largest manifest flock reads. Real ones are a few kilobytes.</summary>
    public int MaxManifestBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>The most manifests flock reads to find which approved image a layer belongs to.</summary>
    public int MaxManifestsPerLookup { get; set; } = 64;
}

/// <summary>
/// Container images through the OCI Distribution API, enough for <c>docker pull</c>, containerd,
/// Podman and Kubernetes nodes to pull through flock. A version is an image digest: flock approves
/// <c>docker.io/library/alpine@sha256:...</c>, never a tag. A tag is served only while upstream
/// points it at an approved digest, and every layer only when it belongs to an approved image.
/// </summary>
/// <remarks>
/// Nothing is cached. Each pull reads the approved manifests again upstream (they are small), checks
/// each against its digest, and finds the requested manifest or blob among what they point at. The
/// gate then verifies the bytes against their digest while streaming them.
/// </remarks>
public sealed class OciProvider(IHttpClientFactory clients, IOptions<OciProviderOptions> options) : IEcosystemProvider
{
    public const string HttpClientName = RegistryClient.HttpClientName;

    private readonly RegistryClient _registry = new(clients, options);

    public string Ecosystem => "oci";

    public bool UsesDistributionApi => true;

    public PackageRequest Parse(string path) => OciRequestParser.Parse(path, options.Value.Registries);

    public Lockfile ReadLockfile(string content) => ImageListReader.Read(content, options.Value.Registries);

    /// <summary>
    /// Which approved digests upstream still has. Clients never ask for this (they pull by reference),
    /// but the nightly head count does, to find images deleted upstream.
    /// </summary>
    public async Task<ProviderMetadata> GetMetadataAsync(
        MetadataRequest request,
        IReadOnlyCollection<ApprovedVersion> approved,
        GatewayContext context,
        CancellationToken cancellationToken)
    {
        var image = Image(request.Name);
        var present = new List<string>();
        var missing = new List<string>();
        var changed = new List<string>();
        foreach (var version in Usable(approved).Where(v => request.Version is null || v == request.Version))
        {
            try
            {
                await _registry.ManifestAsync(image, version, cancellationToken);
                present.Add(version);
            }
            catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.NotFound)
            {
                missing.Add(version);
            }
            catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.Mismatch)
            {
                changed.Add(version);
            }
        }

        var body = new JsonObject { ["name"] = image.ToString(), ["digests"] = new JsonArray([.. present.Select(d => (JsonNode)d)]) };
        return new ProviderMetadata(JsonSerializer.SerializeToUtf8Bytes(body), "application/json", missing, changed);
    }

    public Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken) =>
        throw new UpstreamException(UpstreamFailure.NotFound, "Images are pulled by manifest and blob, not as one artifact.");

    public async Task<ContentAnswer> OpenApprovedContentAsync(ContentRequest request, IReadOnlyCollection<ApprovedVersion> approved, CancellationToken cancellationToken)
    {
        var image = Image(request.Name);
        var roots = Usable(approved).ToList();

        // A tag is only a pointer: find where it points now, then decide on that digest.
        Manifest? tagged = null;
        var reference = request.Reference;
        if (request.Kind == ContentKind.Manifest && !OciNames.IsDigest(reference))
        {
            tagged = await _registry.ManifestAsync(image, reference, cancellationToken);
            reference = tagged.Digest;
        }

        string? root;
        try
        {
            root = request.Kind == ContentKind.Manifest && roots.Contains(reference, StringComparer.Ordinal)
                ? reference
                : await FindRootAsync(image, roots, reference, request.Kind, cancellationToken);
        }
        catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.NotFound && tagged is not null)
        {
            // The approved images are gone, but the tag points somewhere else anyway: say where.
            root = null;
        }

        if (root is null)
        {
            var what = tagged is null ? $"{image}@{reference}" : $"{image}:{request.Reference}";
            var reason = tagged is null
                ? $"{what} isn't part of any approved image of {image}."
                : $"{what} points to {reference} upstream, which isn't approved.";
            return new ContentRefused(reason, request.Kind == ContentKind.Manifest ? reference : null);
        }

        var expected = OciNames.Integrity(reference);
        if (request.Kind == ContentKind.Blob)
        {
            return new ApprovedContent(await _registry.BlobAsync(image, reference, cancellationToken), expected, root);
        }

        var manifest = tagged ?? await _registry.ManifestAsync(image, reference, cancellationToken);
        var artifact = new UpstreamArtifact(new MemoryStream(manifest.Content, writable: false), manifest.Content.Length, manifest.MediaType)
        {
            Headers = new Dictionary<string, string> { ["Docker-Content-Digest"] = manifest.Digest },
        };
        return new ApprovedContent(artifact, expected, root);
    }

    public async Task<IReadOnlyDictionary<string, Integrity?>> GetUpstreamIntegritiesAsync(
        string name,
        IReadOnlyCollection<string> versions,
        CancellationToken cancellationToken)
    {
        var facts = await DescribeVersionsAsync(name, versions, cancellationToken);
        return facts.ToDictionary(f => f.Key, f => f.Value?.Integrity, StringComparer.Ordinal);
    }

    /// <summary>
    /// Each digest's hash (the digest itself, once upstream's manifest is checked against it) and when the
    /// image was built, from its config. An image upstream no longer has maps to null.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, VersionFacts?>> DescribeVersionsAsync(
        string name,
        IReadOnlyCollection<string> versions,
        CancellationToken cancellationToken)
    {
        var image = Image(name);
        var facts = new Dictionary<string, VersionFacts?>(StringComparer.Ordinal);
        foreach (var version in versions.Distinct(StringComparer.Ordinal))
        {
            if (!OciNames.IsDigest(version))
            {
                facts[version] = null;
                continue;
            }

            Manifest manifest;
            try
            {
                manifest = await _registry.ManifestAsync(image, version, cancellationToken);
            }
            catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.NotFound)
            {
                facts[version] = null;
                continue;
            }

            facts[version] = new VersionFacts(OciNames.Integrity(version)) { PublishedAt = await CreatedAsync(image, manifest, cancellationToken) };
        }

        return facts;
    }

    /// <summary>When the image was built, from its config (the first platform's, for an index). Null when it doesn't say.</summary>
    private async Task<DateTimeOffset?> CreatedAsync(ImageName image, Manifest manifest, CancellationToken cancellationToken)
    {
        try
        {
            if (manifest.IsIndex)
            {
                if (manifest.Manifests.Count == 0)
                {
                    return null;
                }

                manifest = await _registry.ManifestAsync(image, manifest.Manifests[0], cancellationToken);
            }

            if (manifest.IsIndex || manifest.Blobs.Count == 0)
            {
                return null;
            }

            await using var config = await _registry.BlobAsync(image, manifest.Blobs[0], cancellationToken);
            var json = await JsonNode.ParseAsync(config.Content, cancellationToken: cancellationToken);
            return json?["created"] is JsonValue created && created.TryGetValue<DateTimeOffset>(out var at) ? at : null;
        }
        catch (Exception ex) when (ex is UpstreamException or JsonException or HttpRequestException)
        {
            // Evidence, not a decision: an image whose build date can't be read is still described.
            return null;
        }
    }

    /// <summary>
    /// Walks from the approved digests through what they point at (index to platform manifests, manifests
    /// to config and layers) until <paramref name="target"/> turns up, and returns the approved digest it
    /// belongs to. Each manifest is checked against its digest before it is trusted.
    /// </summary>
    private async Task<string?> FindRootAsync(ImageName image, List<string> roots, string target, ContentKind kind, CancellationToken cancellationToken)
    {
        var queue = new Queue<(string Digest, string Root)>(roots.Select(r => (r, r)));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var read = 0;
        var missing = 0;
        while (queue.Count > 0 && read < options.Value.MaxManifestsPerLookup)
        {
            var (digest, root) = queue.Dequeue();
            if (!seen.Add(digest))
            {
                continue;
            }

            Manifest manifest;
            try
            {
                manifest = await _registry.ManifestAsync(image, digest, cancellationToken);
                read++;
            }
            catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.NotFound)
            {
                missing++;
                continue;
            }

            if ((kind == ContentKind.Manifest ? manifest.Manifests : manifest.Blobs).Contains(target, StringComparer.Ordinal))
            {
                return root;
            }

            foreach (var child in manifest.Manifests)
            {
                queue.Enqueue((child, root));
            }
        }

        if (missing > 0 && missing == roots.Count)
        {
            throw new UpstreamException(UpstreamFailure.NotFound, $"The registry no longer has the approved images of {image}.");
        }

        return null;
    }

    private ImageName Image(string name) =>
        OciNames.TryParse(name, options.Value.Registries, out var image)
            ? image
            : throw new UpstreamException(UpstreamFailure.NotFound, $"'{name}' isn't an image from a registry flock reads from.");

    /// <summary>Approved digests whose recorded hash is the digest itself. Anything else is treated as not approved.</summary>
    private static IEnumerable<string> Usable(IEnumerable<ApprovedVersion> approved) =>
        approved.Where(a => OciNames.IsDigest(a.Version) && OciNames.Integrity(a.Version) == a.Integrity).Select(a => a.Version);
}

public static class OciProviderRegistration
{
    /// <summary>Adds the OCI provider. It reads from Docker Hub, GHCR, Quay, MCR, registry.k8s.io, GCR and ECR Public by default.</summary>
    public static IServiceCollection AddOciProvider(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OciProviderOptions>().Bind(configuration.GetSection(OciProviderOptions.Section));
        services.AddHttpClient(RegistryClient.HttpClientName, client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("flock/1.0 (+https://github.com/tnbozman/flock)");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None });
        services.AddSingleton<IEcosystemProvider, OciProvider>();
        return services;
    }
}
