using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Flock.Providers.PyPI;

/// <summary>Settings under <c>Providers:pypi</c>.</summary>
public sealed class PyPIProviderOptions
{
    public const string Section = "Providers:pypi";

    /// <summary>The upstream package index's Simple Repository API. It must answer PEP 691 JSON.</summary>
    public Uri Upstream { get; set; } = new("https://pypi.org/simple/");

    /// <summary>
    /// Hosts flock will download distribution files from, besides the index's own. A file link to
    /// any other host is refused, so a tampered index can't point the gate somewhere else.
    /// </summary>
    public IList<string> FileHosts { get; } = ["files.pythonhosted.org"];

    /// <summary>How long to wait for upstream before answering 502.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// The Python Package Index, through its Simple Repository API (PEP 503 and PEP 691), enough for
/// <c>pip</c>, <c>uv</c> and <c>poetry</c> to install through flock.
/// </summary>
/// <remarks>
/// A PyPI release is several files (an sdist and wheels). flock approves a release at a digest of
/// its files' sha256 hashes (<see cref="PyPIProject.Digest"/>), and each download is verified
/// against that file's own hash, read from an upstream file list that still matches the digest.
/// </remarks>
public sealed class PyPIProvider(IHttpClientFactory clients, IOptions<PyPIProviderOptions> options) : IEcosystemProvider
{
    public const string HttpClientName = "flock-upstream-pypi";
    public const string FilesHttpClientName = "flock-upstream-pypi-files";

    public string Ecosystem => "pypi";

    /// <summary>
    /// The hash flock records for a release: sha256 over its files' sha256 hashes (lower-case hex),
    /// sorted, one per line.
    /// </summary>
    public static Integrity ReleaseDigest(IEnumerable<string> sha256Hashes) => PyPIProject.Digest(sha256Hashes);

    public PackageRequest Parse(string path) => PyPIRequestParser.Parse(path);

    public async Task<ProviderMetadata> GetMetadataAsync(
        MetadataRequest request,
        IReadOnlyCollection<ApprovedVersion> approved,
        GatewayContext context,
        CancellationToken cancellationToken)
    {
        if (request.Version is not null)
        {
            throw new UpstreamException(UpstreamFailure.NotFound, "The Simple Repository API has no per-version pages.");
        }

        var project = await FetchAsync(request.Name, cancellationToken);
        var filtered = PyPIMetadataWriter.Filter(project, approved);
        var json = context.Accept?.Contains(PyPIMetadataWriter.Json, StringComparison.OrdinalIgnoreCase) == true;
        var html = context.Accept?.Contains(PyPIMetadataWriter.Html, StringComparison.OrdinalIgnoreCase) == true;
        var deprecated = project.Unsupported is { } unsupported
            ? filtered.Versions.ToDictionary(v => v, _ => unsupported, StringComparer.Ordinal)
            : new Dictionary<string, string>();
        return (json
            ? new ProviderMetadata(PyPIMetadataWriter.WriteJson(request.Name, filtered, context.BaseUrl), PyPIMetadataWriter.Json, filtered.MissingUpstream, filtered.Mismatched)
            : new ProviderMetadata(PyPIMetadataWriter.WriteHtml(request.Name, filtered, context.BaseUrl), html ? PyPIMetadataWriter.Html : "text/html; charset=utf-8", filtered.MissingUpstream, filtered.Mismatched))
            with
        { Deprecated = deprecated };
    }

    public async Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken)
    {
        var project = await FetchAsync(request.Name, cancellationToken);
        var file = project.Release(request.Version)?.FirstOrDefault(f => f.FileName == request.FileName)
            ?? throw new UpstreamException(UpstreamFailure.NotFound, $"The package index no longer has {request.FileName}.");
        return await DownloadAsync(file, cancellationToken);
    }

    public async Task<ApprovedArtifact?> OpenApprovedArtifactAsync(ArtifactRequest request, ApprovedVersion approved, CancellationToken cancellationToken)
    {
        var project = await FetchAsync(request.Name, cancellationToken);
        var release = project.Release(request.Version);
        if (release is null || PyPIProject.IsYanked(release))
        {
            throw new UpstreamException(UpstreamFailure.NotFound, $"The package index no longer has {request.Name} {request.Version} (deleted or yanked).");
        }

        var files = PyPIProject.ApprovedFiles(release, approved.Integrity)
            ?? throw new UpstreamException(UpstreamFailure.Mismatch, $"The files of {request.Name} {request.Version} no longer match the ones approved.");
        if (files.FirstOrDefault(f => f.FileName == request.FileName) is not { } file)
        {
            return null;
        }

        var expected = Integrity.FromDigest("sha256", Convert.FromHexString(file.Sha256));
        return new ApprovedArtifact(await DownloadAsync(file, cancellationToken), expected);
    }

    public async Task<PackageArchive?> OpenArchiveAsync(string name, string version, ApprovedVersion? approved, CancellationToken cancellationToken)
    {
        var project = await FetchAsync(PyPINames.Normalize(name), cancellationToken);
        var release = project.Release(version);
        if (release is null || PyPIProject.IsYanked(release))
        {
            throw new UpstreamException(UpstreamFailure.NotFound, $"The package index no longer has {name} {version} (deleted or yanked).");
        }

        var files = approved is null
            ? release
            : PyPIProject.ApprovedFiles(release, approved.Integrity)
                ?? throw new UpstreamException(UpstreamFailure.Mismatch, $"The files of {name} {version} no longer match the ones approved.");
        var file = PyPIProject.ArchiveToCompare(files)
            ?? throw new UpstreamException(UpstreamFailure.NotFound, $"{name} {version} has no sdist or wheel flock can read.");
        var format = file.IsWheel || file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ArchiveFormat.Zip : ArchiveFormat.TarGzip;
        var expected = Integrity.FromDigest("sha256", Convert.FromHexString(file.Sha256));
        return new PackageArchive(await DownloadAsync(file, cancellationToken), file.FileName, format, expected);
    }

    public Lockfile ReadLockfile(string content) => RequirementsReader.Read(content);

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
        var project = await FetchAsync(PyPINames.Normalize(name), cancellationToken);
        return PyPIVersionFacts.Describe(project, versions);
    }

    private async Task<PyPIProject> FetchAsync(string name, CancellationToken cancellationToken)
    {
        var path = $"{Uri.EscapeDataString(name)}/";
        using var message = new HttpRequestMessage(HttpMethod.Get, path);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(PyPIMetadataWriter.Json));
        using var response = await SendAsync(HttpClientName, message, name, cancellationToken);
        var type = response.Content.Headers.ContentType?.MediaType;
        if (type is not null && !type.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The package index answered {type} for {name}. flock needs an index that speaks PEP 691 JSON.");
        }

        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var page = await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken) as JsonObject
                ?? throw new UpstreamException(UpstreamFailure.Invalid, $"The package index's page for {name} isn't a JSON object.");
            return PyPIProject.Read(name, page, response.RequestMessage?.RequestUri ?? new Uri(Upstream, path));
        }
        catch (JsonException ex)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The package index's page for {name} isn't valid JSON.", ex);
        }
    }

    private Uri Upstream => options.Value.Upstream.AbsoluteUri.EndsWith('/') ? options.Value.Upstream : new Uri(options.Value.Upstream.AbsoluteUri + "/");

    private async Task<UpstreamArtifact> DownloadAsync(DistributionFile file, CancellationToken cancellationToken)
    {
        var allowed = file.Url.Scheme is "https" || (file.Url.Scheme is "http" && Upstream.Scheme is "http");
        var hosts = options.Value.FileHosts.Append(Upstream.Host);
        if (!allowed || !hosts.Contains(file.Url.Host, StringComparer.OrdinalIgnoreCase))
        {
            throw new UpstreamException(UpstreamFailure.Invalid,
                $"The package index points {file.FileName} at {file.Url.Host}, which isn't the index or one of Providers:pypi:FileHosts.");
        }

        using var message = new HttpRequestMessage(HttpMethod.Get, file.Url);
        var response = await SendAsync(FilesHttpClientName, message, file.FileName, cancellationToken);
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new UpstreamArtifact(stream, response.Content.Headers.ContentLength, "application/octet-stream", response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string client, HttpRequestMessage message, string what, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.Value.Timeout);
            response = await clients.CreateClient(client).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"The package index didn't answer for {what}.", ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw status is HttpStatusCode.NotFound or HttpStatusCode.Gone
            ? new UpstreamException(UpstreamFailure.NotFound, $"The package index no longer has {what}.")
            : new UpstreamException(UpstreamFailure.Unavailable, $"The package index answered {(int)status} for {what}.");
    }
}

public static class PyPIProviderRegistration
{
    /// <summary>Adds the PyPI provider. Its upstream defaults to pypi.org.</summary>
    public static IServiceCollection AddPyPIProvider(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PyPIProviderOptions>().Bind(configuration.GetSection(PyPIProviderOptions.Section));
        services.AddHttpClient(PyPIProvider.HttpClientName, (sp, client) =>
        {
            var upstream = sp.GetRequiredService<IOptions<PyPIProviderOptions>>().Value.Upstream;
            client.BaseAddress = upstream.AbsoluteUri.EndsWith('/') ? upstream : new Uri(upstream.AbsoluteUri + "/");
            Defaults(client);
        });
        services.AddHttpClient(PyPIProvider.FilesHttpClientName, Defaults);
        services.AddSingleton<IEcosystemProvider, PyPIProvider>();
        return services;
    }

    private static void Defaults(HttpClient client)
    {
        client.Timeout = Timeout.InfiniteTimeSpan;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("flock/1.0 (+https://github.com/tnbozman/flock)");
    }
}
