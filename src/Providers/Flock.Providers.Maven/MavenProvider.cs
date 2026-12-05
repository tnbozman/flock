using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Flock.Providers.Maven;

/// <summary>Settings under <c>Providers:maven</c>.</summary>
public sealed class MavenProviderOptions
{
    public const string Section = "Providers:maven";

    /// <summary>The upstream Maven 2 repository. Maven Central by default.</summary>
    public Uri Upstream { get; set; } = new("https://repo1.maven.org/maven2/");

    /// <summary>How long to wait for upstream before answering 502.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How many times to wait and ask again when upstream answers 429 (too many requests).</summary>
    public int RetriesWhenThrottled { get; set; } = 3;
}

/// <summary>
/// Maven repositories (Maven Central by default), in the Maven 2 layout that mvn and Gradle read.
/// </summary>
/// <remarks>
/// A Maven version is several files (a pom, usually a jar, often a Gradle module and sources), and Maven
/// Central publishes only md5 and sha1 checksums for most of them. So when a version is described for
/// approval, flock downloads each of its files, checks them against upstream's checksum files and the
/// Gradle module's hashes, and hashes them itself: the version is approved at the sha256 of that
/// <see cref="FileManifest"/>, and every later download is verified against its own file's sha256.
/// </remarks>
public sealed class MavenProvider(IHttpClientFactory clients, IOptions<MavenProviderOptions> options) : IEcosystemProvider
{
    public const string HttpClientName = "flock-upstream-maven";

    /// <summary>What the vet check says about a Maven plugin: its code runs inside every build that uses it.</summary>
    public const string BuildPlugin = "build plugin: runs its code inside the build";

    /// <summary>Packagings whose main file is a jar.</summary>
    private static readonly HashSet<string> JarPackagings = new(StringComparer.Ordinal)
    {
        "jar", "bundle", "maven-plugin", "ejb", "eclipse-plugin", "hk2-jar", "takari-jar", "takari-maven-plugin", "java-source", "javadoc", "test-jar",
    };

    public string Ecosystem => "maven";

    public PackageRequest Parse(string path) => MavenRequestParser.Parse(path);

    public async Task<ProviderMetadata> GetMetadataAsync(
        MetadataRequest request,
        IReadOnlyCollection<ApprovedVersion> approved,
        GatewayContext context,
        CancellationToken cancellationToken)
    {
        var coordinates = Coordinates(request.Name);
        var metadata = await MetadataAsync(coordinates, cancellationToken);
        var listed = metadata.Versions.ToHashSet(StringComparer.Ordinal);
        var served = new List<string>();
        var missing = new List<string>();
        foreach (var version in approved.Select(a => a.Version).Distinct(StringComparer.Ordinal))
        {
            // Central's version lists are sometimes incomplete, so a version they leave out is only lost
            // when its pom is gone too.
            if (listed.Contains(version) || await ExistsAsync(coordinates, version, cancellationToken))
            {
                served.Add(version);
            }
            else
            {
                missing.Add(version);
            }
        }

        var order = metadata.Versions.Select((v, i) => (v, i)).ToDictionary(x => x.v, x => x.i, StringComparer.Ordinal);
        served.Sort((a, b) => order.TryGetValue(a, out var x) && order.TryGetValue(b, out var y) ? x.CompareTo(y) : MavenVersion.Instance.Compare(a, b));
        missing.Sort(StringComparer.Ordinal);
        var content = MavenXml.WriteMetadata(coordinates, served, metadata.LastUpdated);
        return request.Checksum is { } algorithm
            ? new ProviderMetadata(Encoding.ASCII.GetBytes(Checksum(algorithm, content)), "text/plain", missing, [])
            : new ProviderMetadata(content, "application/xml", missing, []);
    }

    public async Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken)
    {
        var coordinates = Coordinates(request.Name);
        return await DownloadAsync(MavenRequestParser.FilePath(coordinates, request.Version, request.FileName), request.FileName, cancellationToken);
    }

    public async Task<ApprovedArtifact?> OpenApprovedArtifactAsync(ArtifactRequest request, ApprovedVersion approved, CancellationToken cancellationToken)
    {
        var coordinates = Coordinates(request.Name);
        if (!FileManifest.TryRead(approved.Files, approved.Integrity, out var manifest))
        {
            throw new UpstreamException(UpstreamFailure.Mismatch,
                $"flock's record of the files approved for {coordinates.Gav(request.Version)} doesn't match the hash it was approved at.");
        }

        var (file, checksum) = MavenRequestParser.SplitChecksum(request.FileName);
        if (!manifest.Files.TryGetValue(file, out var approvedFile))
        {
            return null;
        }

        if (checksum is not null)
        {
            // Written from the hashes flock recorded, so a client's own check agrees with the bytes the gate verifies.
            var text = Encoding.ASCII.GetBytes(checksum == "sha1" ? approvedFile.Sha1 : approvedFile.Sha256);
            var written = new UpstreamArtifact(new MemoryStream(text), text.Length, "text/plain");
            return new ApprovedArtifact(written, Integrity.FromDigest("sha256", SHA256.HashData(text)));
        }

        var artifact = await DownloadAsync(MavenRequestParser.FilePath(coordinates, request.Version, file), file, cancellationToken);
        return new ApprovedArtifact(artifact, manifest.ExpectedFor(file)!);
    }

    public async Task<PackageArchive?> OpenArchiveAsync(string name, string version, ApprovedVersion? approved, CancellationToken cancellationToken)
    {
        var coordinates = Coordinates(name);
        FileManifest? manifest;
        if (approved is not null)
        {
            if (!FileManifest.TryRead(approved.Files, approved.Integrity, out manifest))
            {
                throw new UpstreamException(UpstreamFailure.Mismatch,
                    $"flock's record of the files approved for {coordinates.Gav(version)} doesn't match the hash it was approved at.");
            }
        }
        else
        {
            manifest = (MavenCoordinates.IsVersion(version) ? await DescribeAsync(coordinates, version, cancellationToken) : null)?.Files
                ?? throw new UpstreamException(UpstreamFailure.NotFound, $"Maven Central has no {coordinates.Gav(version)}.");
        }

        // The artifact's own code: the jar (or war, ear, aar...) beside the pom, never sources or javadoc.
        var stem = coordinates.Stem(version);
        var main = manifest.Files.Keys
            .Where(f => f.StartsWith(stem + ".", StringComparison.Ordinal) && ArchiveExtensions.Contains(Path.GetExtension(f)))
            .Order(StringComparer.Ordinal)
            .FirstOrDefault()
            ?? throw new UpstreamException(UpstreamFailure.NotFound, $"{coordinates.Gav(version)} is a pom only: there is no code to compare.");
        var artifact = await DownloadAsync(MavenRequestParser.FilePath(coordinates, version, main), main, cancellationToken);
        return new PackageArchive(artifact, main, ArchiveFormat.Zip, manifest.ExpectedFor(main)!);
    }

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.Ordinal) { ".jar", ".war", ".ear", ".aar", ".rar" };

    public Lockfile ReadLockfile(string content) => MavenLockfileReader.Read(content);

    public async Task<IReadOnlyDictionary<string, Integrity?>> GetUpstreamIntegritiesAsync(
        string name,
        IReadOnlyCollection<string> versions,
        CancellationToken cancellationToken)
    {
        var facts = await DescribeVersionsAsync(name, versions, cancellationToken);
        return facts.ToDictionary(f => f.Key, f => f.Value?.Integrity, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, VersionFacts?>> DescribeVersionsAsync(
        string name,
        IReadOnlyCollection<string> versions,
        CancellationToken cancellationToken)
    {
        var coordinates = Coordinates(name);
        var listed = (await MetadataAsync(coordinates, cancellationToken)).Versions;
        var resembles = MavenPopularPackages.Resembles(coordinates);
        var facts = new Dictionary<string, VersionFacts?>(StringComparer.Ordinal);
        foreach (var version in versions.Distinct(StringComparer.Ordinal))
        {
            var described = MavenCoordinates.IsVersion(version) ? await DescribeAsync(coordinates, version, cancellationToken) : null;
            facts[version] = described is null ? null : described with
            {
                PreviousVersion = listed.Where(v => MavenVersion.Instance.Compare(v, version) < 0).Max(MavenVersion.Instance),
                ResemblesPopular = resembles,
            };
        }

        return facts;
    }

    /// <summary>The files of one version, hashed, or null when upstream has no pom for it.</summary>
    private async Task<VersionFacts?> DescribeAsync(MavenCoordinates coordinates, string version, CancellationToken cancellationToken)
    {
        var stem = coordinates.Stem(version);
        var directory = coordinates.VersionDirectory(version);
        var pom = await FetchAsync(directory + stem + ".pom", cancellationToken);
        if (pom is null)
        {
            return null;
        }

        var packaging = MavenXml.Packaging(pom.Value.Content, $"pom for {coordinates.Gav(version)}");
        var files = new List<ManifestFile> { await VerifyAsync(directory, stem + ".pom", pom.Value.Content, null, cancellationToken) };
        var module = await FetchAsync(directory + stem + ".module", cancellationToken);
        if (module is not null)
        {
            files.Add(await VerifyAsync(directory, stem + ".module", module.Value.Content, null, cancellationToken));
            foreach (var (file, sha256) in ModuleFiles(module.Value.Content, stem, coordinates.Gav(version)))
            {
                files.Add(await HashAsync(directory, file, sha256, required: true, cancellationToken) ?? throw new InvalidOperationException());
            }
        }
        else if (MainFile(packaging, stem) is { } main && await HashAsync(directory, main, null, required: false, cancellationToken) is { } hashed)
        {
            // A relocation pom declares jar packaging but has no jar: it's a pom-only version.
            files.Add(hashed);
        }

        var manifest = FileManifest.Create(files);
        var plugin = packaging is "maven-plugin" or "takari-maven-plugin" || coordinates.Artifact.EndsWith(".gradle.plugin", StringComparison.Ordinal);
        return new VersionFacts(manifest.Digest)
        {
            Files = manifest,
            PublishedAt = pom.Value.LastModified,
            InstallScripts = plugin ? [BuildPlugin] : [],
        };
    }

    /// <summary>The file a packaging puts beside the pom, such as <c>x-1.0.jar</c>, or null for pom-only versions.</summary>
    internal static string? MainFile(string packaging, string stem) => packaging switch
    {
        "pom" => null,
        "war" or "ear" or "rar" or "aar" or "zip" or "nar" => $"{stem}.{packaging}",
        _ when JarPackagings.Contains(packaging) => $"{stem}.jar",
        _ => $"{stem}.jar",
    };

    /// <summary>The files a Gradle module's variants list in the same directory, with the sha256 Gradle recorded.</summary>
    private static IEnumerable<(string File, string? Sha256)> ModuleFiles(byte[] module, string stem, string what)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(module);
        }
        catch (JsonException ex)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The Gradle module of {what} isn't valid JSON.", ex);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in (root?["variants"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(v => (v["files"] as JsonArray ?? []).OfType<JsonObject>()))
        {
            var url = file["url"]?.GetValue<string>();
            if (url is null || url.Contains('/', StringComparison.Ordinal) || !url.StartsWith(stem, StringComparison.Ordinal) || url.Length <= stem.Length || url[stem.Length] is not ('.' or '-') || !seen.Add(url))
            {
                // Files elsewhere (another module's) are approved with that module, not this one.
                continue;
            }

            yield return (url, file["sha256"]?.GetValue<string>()?.ToLowerInvariant());
        }
    }

    /// <summary>Hashes a file already in memory and checks upstream's sha1 file agrees.</summary>
    private async Task<ManifestFile> VerifyAsync(string directory, string file, byte[] content, string? sha256, CancellationToken cancellationToken)
    {
        using var sha256Hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1Hasher = Sha1();
        sha256Hasher.AppendData(content);
        sha1Hasher.AppendData(content);
        return await CheckAsync(directory, file, sha256Hasher.GetHashAndReset(), sha1Hasher.GetHashAndReset(), sha256, cancellationToken);
    }

    /// <summary>Streams a file from upstream to hash it, keeping nothing. Null when it isn't there and isn't <paramref name="required"/>.</summary>
    private async Task<ManifestFile?> HashAsync(string directory, string file, string? sha256, bool required, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, directory + file);
        using var response = await SendAsync(message, file, allowNotFound: !required, cancellationToken);
        if (response is null)
        {
            return null;
        }

        using var sha256Hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1Hasher = Sha1();
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                sha256Hasher.AppendData(buffer, 0, read);
                sha1Hasher.AppendData(buffer, 0, read);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"The repository stopped sending {file}.", ex);
        }

        return await CheckAsync(directory, file, sha256Hasher.GetHashAndReset(), sha1Hasher.GetHashAndReset(), sha256, cancellationToken);
    }

    /// <summary>
    /// Checks the hashes flock computed against what upstream publishes: the Gradle module's sha256, when it
    /// lists one, and the repository's <c>.sha1</c> file, when there is one. Any disagreement means upstream
    /// is serving something other than what was published, and nothing can be approved.
    /// </summary>
    private async Task<ManifestFile> CheckAsync(string directory, string file, byte[] sha256, byte[] sha1, string? publishedSha256, CancellationToken cancellationToken)
    {
        var sha256Hex = Convert.ToHexStringLower(sha256);
        var sha1Hex = Convert.ToHexStringLower(sha1);
        if (publishedSha256 is not null && publishedSha256 != sha256Hex)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"{file} doesn't match the sha256 its Gradle module records.");
        }

        var sidecar = await FetchAsync(directory + file + ".sha1", cancellationToken);
        if (sidecar is not null)
        {
            var published = Encoding.ASCII.GetString(sidecar.Value.Content).Trim().Split(' ', '\t', '\n')[0].ToLowerInvariant();
            if (published.Length == 40 && published != sha1Hex)
            {
                throw new UpstreamException(UpstreamFailure.Invalid, $"{file} doesn't match the sha1 the repository publishes for it.");
            }
        }

        return new ManifestFile(file, sha256Hex, sha1Hex);
    }

    // SHA-1 is computed only to write the .sha1 files Maven clients ask for, and to compare with the
    // repository's own. flock never verifies anything with it.
#pragma warning disable CA5350
    private static IncrementalHash Sha1() => IncrementalHash.CreateHash(HashAlgorithmName.SHA1);

    private static string Checksum(string algorithm, byte[] content) => algorithm switch
    {
        "sha1" => Convert.ToHexStringLower(SHA1.HashData(content)),
        _ => Convert.ToHexStringLower(SHA256.HashData(content)),
    };
#pragma warning restore CA5350

    private static MavenCoordinates Coordinates(string name) =>
        MavenCoordinates.TryParse(name, out var coordinates)
            ? coordinates
            : throw new UpstreamException(UpstreamFailure.NotFound, $"'{name}' isn't a Maven group and artifact id.");

    private async Task<MavenMetadata> MetadataAsync(MavenCoordinates coordinates, CancellationToken cancellationToken)
    {
        // Some old artifacts have no metadata at all; their poms still say which versions exist.
        var fetched = await FetchAsync(coordinates.Directory + MavenRequestParser.Metadata, cancellationToken);
        return fetched is null ? new MavenMetadata([], null) : MavenXml.ReadMetadata(fetched.Value.Content, $"metadata for {coordinates.Gav()}");
    }

    private async Task<bool> ExistsAsync(MavenCoordinates coordinates, string version, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Head, coordinates.VersionDirectory(version) + coordinates.Stem(version) + ".pom");
        using var response = await SendAsync(message, coordinates.Gav(version), allowNotFound: true, cancellationToken);
        return response is not null;
    }

    /// <summary>A small file, read whole: metadata, a pom, a module, a checksum. Null when upstream doesn't have it.</summary>
    private async Task<(byte[] Content, DateTimeOffset? LastModified)?> FetchAsync(string path, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await SendAsync(message, path, allowNotFound: true, cancellationToken);
        if (response is null)
        {
            return null;
        }

        try
        {
            return (await response.Content.ReadAsByteArrayAsync(cancellationToken), response.Content.Headers.LastModified);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"The repository stopped sending {path}.", ex);
        }
    }

    private async Task<UpstreamArtifact> DownloadAsync(string path, string file, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, path);
        var response = (await SendAsync(message, file, allowNotFound: false, cancellationToken))!;
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new UpstreamArtifact(stream, response.Content.Headers.ContentLength, ContentType(file), response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static string ContentType(string file) => Path.GetExtension(file) switch
    {
        ".pom" or ".xml" => "application/xml",
        ".jar" or ".war" or ".ear" => "application/java-archive",
        ".module" => "application/json",
        _ => "application/octet-stream",
    };

    private async Task<HttpResponseMessage?> SendAsync(HttpRequestMessage message, string what, bool allowNotFound, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage response;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(options.Value.Timeout);
                using var copy = Copy(message);
                response = await clients.CreateClient(HttpClientName).SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                throw new UpstreamException(UpstreamFailure.Unavailable, $"The Maven repository didn't answer for {what}.", ex);
            }

            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            var status = response.StatusCode;
            var wait = response.Headers.RetryAfter?.Delta;
            response.Dispose();
            if (status == HttpStatusCode.TooManyRequests && attempt < options.Value.RetriesWhenThrottled)
            {
                await Task.Delay(wait is { } delta && delta < TimeSpan.FromSeconds(10) ? delta : TimeSpan.FromSeconds(1 << attempt), cancellationToken);
                continue;
            }

            if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return allowNotFound ? null : throw new UpstreamException(UpstreamFailure.NotFound, $"The Maven repository no longer has {what}.");
            }

            throw new UpstreamException(UpstreamFailure.Unavailable, $"The Maven repository answered {(int)status} for {what}.");
        }
    }

    private static HttpRequestMessage Copy(HttpRequestMessage message) => new(message.Method, message.RequestUri);
}

public static class MavenProviderRegistration
{
    /// <summary>Adds the Maven provider. Its upstream defaults to Maven Central.</summary>
    public static IServiceCollection AddMavenProvider(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<MavenProviderOptions>().Bind(configuration.GetSection(MavenProviderOptions.Section));
        services.AddHttpClient(MavenProvider.HttpClientName, (sp, client) =>
        {
            var upstream = sp.GetRequiredService<IOptions<MavenProviderOptions>>().Value.Upstream;
            client.BaseAddress = upstream.AbsoluteUri.EndsWith('/') ? upstream : new Uri(upstream.AbsoluteUri + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("flock/1.0 (+https://github.com/tnbozman/flock)");
        });
        services.AddSingleton<IEcosystemProvider, MavenProvider>();
        return services;
    }
}
