using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Flock.Providers.Npm;

/// <summary>Settings under <c>Providers:npm</c>.</summary>
public sealed class NpmProviderOptions
{
    public const string Section = "Providers:npm";

    /// <summary>The upstream registry flock streams from.</summary>
    public Uri Upstream { get; set; } = new("https://registry.npmjs.org/");

    /// <summary>How long to wait for upstream before answering 502.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>The npm registry protocol, enough for <c>npm</c>, <c>pnpm</c> and <c>yarn</c> to install through flock.</summary>
public sealed class NpmProvider(IHttpClientFactory clients, IOptions<NpmProviderOptions> options) : IEcosystemProvider
{
    public const string HttpClientName = "flock-upstream-npm";
    private const string Abbreviated = "application/vnd.npm.install-v1+json";

    public string Ecosystem => "npm";

    public PackageRequest Parse(string path) => NpmRequestParser.Parse(path);

    public async Task<ProviderMetadata> GetMetadataAsync(
        MetadataRequest request,
        IReadOnlyCollection<ApprovedVersion> approved,
        GatewayContext context,
        CancellationToken cancellationToken)
    {
        // A version document is cut from the full packument, so one code path filters both.
        var abbreviated = request.Version is null && context.Accept?.Contains(Abbreviated, StringComparison.OrdinalIgnoreCase) == true;
        var packument = await FetchPackumentAsync(request.Name, abbreviated, cancellationToken);

        var filtered = NpmMetadataFilter.Filter(packument, approved, context.BaseUrl);
        JsonNode body = filtered.Document;
        if (request.Version is not null)
        {
            body = filtered.Document["versions"]?[request.Version]?.DeepClone()
                ?? throw new UpstreamException(UpstreamFailure.NotFound, $"{request.Name}@{request.Version} isn't available.");
        }

        return new ProviderMetadata(
            JsonSerializer.SerializeToUtf8Bytes(body),
            abbreviated ? Abbreviated : "application/json",
            filtered.MissingUpstream,
            filtered.Mismatched)
        {
            Deprecated = filtered.Deprecated,
        };
    }

    public Lockfile ReadLockfile(string content) => NpmLockfileReader.Read(content);

    public async Task<IReadOnlyDictionary<string, Integrity?>> GetUpstreamIntegritiesAsync(
        string name,
        IReadOnlyCollection<string> versions,
        CancellationToken cancellationToken)
    {
        var packument = await FetchPackumentAsync(name, abbreviated: true, cancellationToken);
        var upstream = packument["versions"] as JsonObject
            ?? throw new UpstreamException(UpstreamFailure.Invalid, $"The npm registry's answer for {name} has no versions.");
        var hashes = new Dictionary<string, Integrity?>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            hashes[version] = upstream[version]?["dist"]?["integrity"] is JsonValue integrity && integrity.TryGetValue<string>(out var value)
                ? Integrity.Strongest(value)
                : null;
        }

        return hashes;
    }

    public async Task<IReadOnlyDictionary<string, VersionFacts?>> DescribeVersionsAsync(
        string name,
        IReadOnlyCollection<string> versions,
        CancellationToken cancellationToken)
    {
        // The full packument: the abbreviated one leaves out publishers, scripts and times.
        var packument = await FetchPackumentAsync(name, abbreviated: false, cancellationToken);
        return NpmVersionFacts.Describe(name, packument, versions);
    }

    private async Task<JsonObject> FetchPackumentAsync(string name, bool abbreviated, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, NpmRequestParser.ForUrl(name));
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(abbreviated ? Abbreviated : "application/json"));

        using var response = await SendAsync(message, name, cancellationToken);
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken) as JsonObject
                ?? throw new UpstreamException(UpstreamFailure.Invalid, $"The npm registry's answer for {name} isn't a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The npm registry's answer for {name} isn't valid JSON.", ex);
        }
    }

    public async Task<PackageArchive?> OpenArchiveAsync(string name, string version, ApprovedVersion? approved, CancellationToken cancellationToken)
    {
        var packument = await FetchPackumentAsync(name, abbreviated: true, cancellationToken);
        var dist = packument["versions"]?[version]?["dist"]
            ?? throw new UpstreamException(UpstreamFailure.NotFound, $"The npm registry no longer has {name}@{version}.");
        var integrity = dist["integrity"] is JsonValue i && i.TryGetValue<string>(out var sri) ? Integrity.Strongest(sri) : null;
        if (integrity is null)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The npm registry publishes no sha256 or stronger hash for {name}@{version}.");
        }

        if (approved is not null && !approved.Integrity.Equals(integrity))
        {
            throw new UpstreamException(UpstreamFailure.Mismatch, $"The npm registry's hash for {name}@{version} no longer matches the one approved.");
        }

        // The tarball's own name, from the link upstream gives; the gate's route keeps it in the package's folder.
        var link = dist["tarball"] is JsonValue t && t.TryGetValue<string>(out var url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;
        var fileName = link is null ? null : Uri.UnescapeDataString(link.Segments[^1]);
        if (fileName is null || !fileName.EndsWith(".tgz", StringComparison.Ordinal) || fileName.Contains('/', StringComparison.Ordinal) || fileName.Contains('\\', StringComparison.Ordinal) || fileName.StartsWith('.'))
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The npm registry's tarball link for {name}@{version} isn't one flock can follow.");
        }

        var artifact = await OpenArtifactAsync(new ArtifactRequest(name, version, fileName), cancellationToken);
        return new PackageArchive(artifact, fileName, ArchiveFormat.TarGzip, approved?.Integrity ?? integrity);
    }

    public async Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"{NpmRequestParser.ForUrl(request.Name)}/-/{request.FileName}");
        var response = await SendAsync(message, $"{request.Name}@{request.Version}", cancellationToken);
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

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, string what, CancellationToken cancellationToken)
    {
        var client = clients.CreateClient(HttpClientName);
        HttpResponseMessage response;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.Value.Timeout);
            response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"The npm registry didn't answer for {what}.", ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw status is HttpStatusCode.NotFound or HttpStatusCode.Gone
            ? new UpstreamException(UpstreamFailure.NotFound, $"The npm registry no longer has {what}.")
            : new UpstreamException(UpstreamFailure.Unavailable, $"The npm registry answered {(int)status} for {what}.");
    }
}

public static class NpmProviderRegistration
{
    /// <summary>Adds the npm provider. Its upstream defaults to registry.npmjs.org.</summary>
    public static IServiceCollection AddNpmProvider(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<NpmProviderOptions>().Bind(configuration.GetSection(NpmProviderOptions.Section));
        services.AddHttpClient(NpmProvider.HttpClientName, (sp, client) =>
        {
            var upstream = sp.GetRequiredService<IOptions<NpmProviderOptions>>().Value.Upstream;
            client.BaseAddress = upstream.AbsoluteUri.EndsWith('/') ? upstream : new Uri(upstream.AbsoluteUri + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("flock/1.0 (+https://github.com/tnbozman/flock)");
        });
        services.AddSingleton<IEcosystemProvider, NpmProvider>();
        return services;
    }
}
