using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Flock.Providers.NuGet;

/// <summary>Settings under <c>Providers:nuget</c>.</summary>
public sealed class NuGetProviderOptions
{
    public const string Section = "Providers:nuget";

    /// <summary>The upstream feed's <c>PackageBaseAddress/3.0.0</c> resource (the flat container).</summary>
    public Uri PackageBaseAddress { get; set; } = new("https://api.nuget.org/v3-flatcontainer/");

    /// <summary>The upstream feed's <c>RegistrationsBaseUrl/3.6.0</c> resource, where flock reads published hashes.</summary>
    public Uri Registrations { get; set; } = new("https://api.nuget.org/v3/registration5-gz-semver2/");

    /// <summary>
    /// Hosts flock will read registration pages and catalog entries from, besides the two above. A link
    /// to any other host is refused, so a tampered registration can't point the gate somewhere else.
    /// </summary>
    public IList<string> CatalogHosts { get; } = [];

    /// <summary>How long to wait for upstream before answering 502.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// NuGet's v3 protocol, enough for <c>dotnet restore</c>, Visual Studio and <c>nuget.exe</c> to
/// restore through flock: the service index and the package base address (flat container).
/// </summary>
/// <remarks>
/// flock approves a version at the sha512 nuget.org's catalog publishes for its <c>.nupkg</c>
/// (<c>packageHash</c>), and the gate verifies every download against it. The version list only
/// shows approved versions upstream still lists; it doesn't fetch every catalog entry, so a package
/// whose bytes changed upstream is caught when it is downloaded, and by the nightly head count.
/// </remarks>
public sealed class NuGetProvider(IHttpClientFactory clients, IOptions<NuGetProviderOptions> options) : IEcosystemProvider
{
    public const string HttpClientName = "flock-upstream-nuget";

    public string Ecosystem => "nuget";

    public PackageRequest Parse(string path) => NuGetRequestParser.Parse(path);

    public ProviderDocument? GetDocument(DocumentRequest request, GatewayContext context)
    {
        if (request.Name != NuGetRequestParser.ServiceIndex)
        {
            return null;
        }

        var flat = new Uri(context.BaseUrl, NuGetRequestParser.FlatContainer).AbsoluteUri;
        var index = new JsonObject
        {
            ["version"] = "3.0.0",
            ["resources"] = new JsonArray(
                new JsonObject
                {
                    ["@id"] = flat,
                    ["@type"] = "PackageBaseAddress/3.0.0",
                    ["comment"] = "flock: only approved versions are listed, and every package is verified against the hash recorded at approval.",
                }),
        };
        return new ProviderDocument(JsonSerializer.SerializeToUtf8Bytes(index), "application/json");
    }

    public async Task<ProviderMetadata> GetMetadataAsync(
        MetadataRequest request,
        IReadOnlyCollection<ApprovedVersion> approved,
        GatewayContext context,
        CancellationToken cancellationToken)
    {
        if (request.Version is not null)
        {
            throw new UpstreamException(UpstreamFailure.NotFound, "NuGet's package base address has no per-version metadata.");
        }

        var upstream = await UpstreamVersionsAsync(request.Name, cancellationToken);
        var listed = approved.Where(a => upstream.Contains(a.Version)).Select(a => a.Version).ToList();
        var missing = approved.Select(a => a.Version).Where(v => !upstream.Contains(v)).ToList();
        var body = new JsonObject { ["versions"] = new JsonArray([.. listed.OrderBy(v => v, Comparer<string>.Create(NuGetVersion.Compare)).Select(v => (JsonNode)v)]) };
        return new ProviderMetadata(JsonSerializer.SerializeToUtf8Bytes(body), "application/json", missing, []);
    }

    public async Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken)
    {
        var id = request.Name.ToLowerInvariant();
        var version = NuGetVersion.Normalize(request.Version);
        using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseAddress, $"{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(id)}.{Uri.EscapeDataString(version)}.nupkg"));
        var response = await SendAsync(message, $"{id} {version}", cancellationToken);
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

    public async Task<PackageArchive?> OpenArchiveAsync(string name, string version, ApprovedVersion? approved, CancellationToken cancellationToken)
    {
        var id = name.ToLowerInvariant();
        var normalised = NuGetVersion.TryNormalize(version)
            ?? throw new UpstreamException(UpstreamFailure.NotFound, $"{version} isn't a NuGet version.");
        var facts = await DescribeVersionsAsync(id, [normalised], cancellationToken);
        var integrity = facts.GetValueOrDefault(normalised)?.Integrity
            ?? throw new UpstreamException(UpstreamFailure.NotFound, $"nuget.org no longer has {id} {normalised}.");
        if (approved is not null && !approved.Integrity.Equals(integrity))
        {
            throw new UpstreamException(UpstreamFailure.Mismatch, $"nuget.org's hash for {id} {normalised} no longer matches the one approved.");
        }

        var fileName = $"{id}.{normalised}.nupkg";
        return new PackageArchive(await OpenArtifactAsync(new ArtifactRequest(id, normalised, fileName), cancellationToken), fileName, ArchiveFormat.Zip, integrity);
    }

    public Lockfile ReadLockfile(string content) => PackagesLockReader.Read(content);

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
        var id = name.ToLowerInvariant();
        var entries = await RegistrationAsync(id, cancellationToken);
        var ordered = entries.Keys.Order(Comparer<string>.Create(NuGetVersion.Compare)).ToList();
        var resembles = NuGetPopularPackages.Resembles(id);
        var facts = new Dictionary<string, VersionFacts?>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            var normalised = NuGetVersion.TryNormalize(version);
            if (normalised is null || !entries.TryGetValue(normalised, out var leaf))
            {
                facts[version] = null;
                continue;
            }

            var entry = await GetJsonAsync(leaf, $"{id} {normalised}'s catalog entry", allowMissing: true, cancellationToken);
            if (entry is null)
            {
                facts[version] = null;
                continue;
            }

            facts[version] = new VersionFacts(CatalogHash(entry, id, normalised))
            {
                PreviousVersion = ordered.LastOrDefault(v => NuGetVersion.Compare(v, normalised) < 0),
                PublishedAt = entry["published"] is JsonValue p && p.TryGetValue<DateTimeOffset>(out var at) ? at : null,
                InstallScripts = BuildHooks(entry),
                ResemblesPopular = resembles,
            };
        }

        return facts;
    }

    /// <summary>Files MSBuild or NuGet run on the developer's machine, the .NET form of install scripts.</summary>
    private static string[] BuildHooks(JsonObject entry) =>
        [.. (entry["packageEntries"] as JsonArray ?? [])
            .Select(e => e?["fullName"]?.GetValue<string>())
            .OfType<string>()
            .Select(f => f.Replace('\\', '/'))
            .Where(IsBuildHook)
            .Order(StringComparer.Ordinal)
            .Select(f => f.StartsWith("tools/", StringComparison.OrdinalIgnoreCase)
                ? $"{f}: NuGet runs it when the package is installed in Visual Studio"
                : $"{f}: MSBuild runs it during every build")];

    private static bool IsBuildHook(string file)
    {
        var lower = file.ToLowerInvariant();
        var msbuild = (lower.StartsWith("build/", StringComparison.Ordinal) || lower.StartsWith("buildtransitive/", StringComparison.Ordinal) || lower.StartsWith("buildmultitargeting/", StringComparison.Ordinal))
            && (lower.EndsWith(".props", StringComparison.Ordinal) || lower.EndsWith(".targets", StringComparison.Ordinal));
        return msbuild || lower is "tools/install.ps1" or "tools/init.ps1";
    }

    private static Integrity CatalogHash(JsonObject entry, string id, string version)
    {
        var algorithm = entry["packageHashAlgorithm"]?.GetValue<string>();
        var hash = entry["packageHash"]?.GetValue<string>();
        if (!string.Equals(algorithm, "SHA512", StringComparison.OrdinalIgnoreCase) || !Integrity.TryParse($"sha512-{hash}", out var integrity))
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The catalog entry for {id} {version} has no sha512 package hash flock can use.");
        }

        return integrity;
    }

    /// <summary>Each version the registration lists, normalised, and the catalog entry describing it.</summary>
    private async Task<Dictionary<string, Uri>> RegistrationAsync(string id, CancellationToken cancellationToken)
    {
        var index = await GetJsonAsync(new Uri(RegistrationsBase, $"{Uri.EscapeDataString(id)}/index.json"), $"{id}'s registration", allowMissing: false, cancellationToken)
            ?? throw new UpstreamException(UpstreamFailure.NotFound, $"The NuGet feed doesn't know {id}.");
        var entries = new Dictionary<string, Uri>(StringComparer.Ordinal);
        foreach (var page in index["items"] as JsonArray ?? [])
        {
            var items = page?["items"] as JsonArray;
            if (items is null && page?["@id"]?.GetValue<string>() is { } pageId)
            {
                var fetched = await GetJsonAsync(Trusted(pageId, id), $"{id}'s registration page", allowMissing: false, cancellationToken);
                items = fetched?["items"] as JsonArray;
            }

            foreach (var item in items ?? [])
            {
                var catalog = item?["catalogEntry"];
                var version = NuGetVersion.TryNormalize(catalog?["version"]?.GetValue<string>());
                if (version is not null && catalog?["@id"]?.GetValue<string>() is { } leaf)
                {
                    entries[version] = Trusted(leaf, id);
                }
            }
        }

        return entries;
    }

    private async Task<HashSet<string>> UpstreamVersionsAsync(string id, CancellationToken cancellationToken)
    {
        var page = await GetJsonAsync(new Uri(BaseAddress, $"{Uri.EscapeDataString(id)}/index.json"), $"{id}'s versions", allowMissing: false, cancellationToken)
            ?? throw new UpstreamException(UpstreamFailure.NotFound, $"The NuGet feed doesn't know {id}.");
        if (page["versions"] is not JsonArray versions)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The NuGet feed's version list for {id} has no versions.");
        }

        return [.. versions.Select(v => NuGetVersion.TryNormalize(v?.GetValue<string>())).OfType<string>()];
    }

    private Uri BaseAddress => WithSlash(options.Value.PackageBaseAddress);

    private Uri RegistrationsBase => WithSlash(options.Value.Registrations);

    private static Uri WithSlash(Uri uri) => uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");

    /// <summary>A link from upstream, refused unless it is on a host flock reads from.</summary>
    private Uri Trusted(string link, string id)
    {
        var hosts = options.Value.CatalogHosts.Append(BaseAddress.Host).Append(RegistrationsBase.Host);
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)
            || !(uri.Scheme is "https" || (uri.Scheme is "http" && RegistrationsBase.Scheme is "http"))
            || !hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
        {
            throw new UpstreamException(UpstreamFailure.Invalid,
                $"The NuGet feed's registration for {id} links to {(uri?.Host ?? link)}, which isn't the feed or one of Providers:nuget:CatalogHosts.");
        }

        return uri;
    }

    private async Task<JsonObject?> GetJsonAsync(Uri uri, string what, bool allowMissing, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, uri);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage response;
        try
        {
            response = await SendAsync(message, what, cancellationToken);
        }
        catch (UpstreamException ex) when (allowMissing && ex.Failure == UpstreamFailure.NotFound)
        {
            return null;
        }

        using (response)
        {
            var type = response.Content.Headers.ContentType?.MediaType;
            if (type is not null && !type.Contains("json", StringComparison.OrdinalIgnoreCase) && !type.Contains("octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                throw new UpstreamException(UpstreamFailure.Invalid, $"The NuGet feed answered {type} for {what}.");
            }

            try
            {
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                return await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken) as JsonObject
                    ?? throw new UpstreamException(UpstreamFailure.Invalid, $"The NuGet feed's answer for {what} isn't a JSON object.");
            }
            catch (JsonException ex)
            {
                throw new UpstreamException(UpstreamFailure.Invalid, $"The NuGet feed's answer for {what} isn't valid JSON.", ex);
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, string what, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.Value.Timeout);
            response = await clients.CreateClient(HttpClientName).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"The NuGet feed didn't answer for {what}.", ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw status is HttpStatusCode.NotFound or HttpStatusCode.Gone
            ? new UpstreamException(UpstreamFailure.NotFound, $"The NuGet feed no longer has {what}.")
            : new UpstreamException(UpstreamFailure.Unavailable, $"The NuGet feed answered {(int)status} for {what}.");
    }
}

public static class NuGetProviderRegistration
{
    /// <summary>Adds the NuGet provider. Its upstream defaults to nuget.org.</summary>
    public static IServiceCollection AddNuGetProvider(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<NuGetProviderOptions>().Bind(configuration.GetSection(NuGetProviderOptions.Section));
        services.AddHttpClient(NuGetProvider.HttpClientName, client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("flock/1.0 (+https://github.com/tnbozman/flock)");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli });
        services.AddSingleton<IEcosystemProvider, NuGetProvider>();
        return services;
    }
}
