using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Options;

namespace Flock.Providers.Oci;

/// <summary>A manifest read whole from upstream, and the digest of its bytes.</summary>
internal sealed record Manifest(byte[] Content, string MediaType, string Digest)
{
    /// <summary>Manifests an index points at (one per platform, plus attestations).</summary>
    public IReadOnlyList<string> Manifests { get; init; } = [];

    /// <summary>Blobs an image manifest points at: its config, then its layers.</summary>
    public IReadOnlyList<string> Blobs { get; init; } = [];

    public bool IsIndex { get; init; }
}

/// <summary>
/// Talks to upstream registries with the OCI Distribution API: reads manifests whole (they're small,
/// and a manifest's digest has to be checked before anything else is trusted) and opens blobs to
/// stream. Follows registries' token challenge for anonymous pulls, as Docker Hub and GHCR need.
/// Tokens are kept until they expire; no package bytes are ever kept.
/// </summary>
internal sealed class RegistryClient(IHttpClientFactory clients, IOptions<OciProviderOptions> options)
{
    public const string HttpClientName = "flock-upstream-oci";

    /// <summary>Every manifest type flock can read, so a registry never has to convert one.</summary>
    public static readonly string[] ManifestTypes =
    [
        "application/vnd.oci.image.index.v1+json",
        "application/vnd.docker.distribution.manifest.list.v2+json",
        "application/vnd.oci.image.manifest.v1+json",
        "application/vnd.docker.distribution.manifest.v2+json",
    ];

    private readonly ConcurrentDictionary<(string Registry, string Scope), (string Token, DateTimeOffset Until)> _tokens = new();

    /// <summary>Reads a manifest by digest or tag. When <paramref name="reference"/> is a digest, the bytes must hash to it.</summary>
    /// <exception cref="UpstreamException">NotFound when upstream doesn't have it; Mismatch when its bytes don't match its digest.</exception>
    public async Task<Manifest> ManifestAsync(ImageName image, string reference, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(image, $"manifests/{reference}", HttpMethod.Get, cancellationToken);
        var limit = options.Value.MaxManifestBytes;
        if (response.Content.Headers.ContentLength > limit)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The manifest {image}@{reference} is larger than {limit} bytes.");
        }

        byte[] content;
        try
        {
            content = await ReadLimitedAsync(await response.Content.ReadAsStreamAsync(cancellationToken), limit, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"The registry stopped sending {image}@{reference}.", ex);
        }

        var algorithm = OciNames.IsDigest(reference) && reference.StartsWith("sha512:", StringComparison.Ordinal) ? "sha512" : "sha256";
        var digest = $"{algorithm}:{Convert.ToHexStringLower(algorithm == "sha512" ? SHA512.HashData(content) : SHA256.HashData(content))}";
        if (OciNames.IsDigest(reference) && digest != reference)
        {
            throw new UpstreamException(UpstreamFailure.Mismatch, $"The registry's manifest for {image}@{reference} hashes to {digest}.");
        }

        return Read(content, response.Content.Headers.ContentType?.MediaType, digest, $"{image}@{reference}");
    }

    /// <summary>Opens a blob to stream. The caller verifies it against its digest while copying.</summary>
    public async Task<UpstreamArtifact> BlobAsync(ImageName image, string digest, CancellationToken cancellationToken)
    {
        var response = await SendAsync(image, $"blobs/{digest}", HttpMethod.Get, cancellationToken);
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new UpstreamArtifact(stream, response.Content.Headers.ContentLength, "application/octet-stream", response)
            {
                Headers = new Dictionary<string, string> { ["Docker-Content-Digest"] = digest },
            };
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static Manifest Read(byte[] content, string? contentType, string digest, string what)
    {
        JsonObject json;
        try
        {
            json = JsonNode.Parse(content) as JsonObject ?? throw new UpstreamException(UpstreamFailure.Invalid, $"The manifest for {what} isn't a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The manifest for {what} isn't valid JSON.", ex);
        }

        var mediaType = Text(json["mediaType"]) ?? contentType ?? string.Empty;
        if (json["manifests"] is JsonArray manifests)
        {
            return new Manifest(content, mediaType, digest) { IsIndex = true, Manifests = Digests(manifests) };
        }

        if (json["config"] is JsonObject config)
        {
            var layers = json["layers"] as JsonArray ?? [];
            return new Manifest(content, mediaType, digest) { Blobs = [.. Digests([config]), .. Digests(layers)] };
        }

        throw new UpstreamException(UpstreamFailure.Invalid, $"The manifest for {what} is neither an image index nor an image manifest.");
    }

    private static string[] Digests(IEnumerable<JsonNode?> descriptors) =>
        [.. descriptors.Select(d => Text(d?["digest"])).Where(OciNames.IsDigest).OfType<string>()];

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static async Task<byte[]> ReadLimitedAsync(Stream stream, int limit, CancellationToken cancellationToken)
    {
        await using (stream)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > limit)
                {
                    throw new UpstreamException(UpstreamFailure.Invalid, $"A manifest is larger than {limit} bytes.");
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }

    private async Task<HttpResponseMessage> SendAsync(ImageName image, string path, HttpMethod method, CancellationToken cancellationToken)
    {
        var registry = options.Value.Registries[image.Registry];
        var url = registry.Url ?? throw new UpstreamException(UpstreamFailure.Unavailable, $"Providers:oci:Registries:{image.Registry} has no Url.");
        var uri = new Uri(WithSlash(url), $"v2/{image.Repository}/{path}");
        var scope = $"repository:{image.Repository}:pull";
        var what = $"{image}/{path}";

        var response = await TrySendAsync(method, uri, Cached(image.Registry, scope), what, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            var challenges = response.Headers.WwwAuthenticate.ToList();
            response.Dispose();
            var authorization = await AuthorizeAsync(image.Registry, registry, scope, challenges, cancellationToken)
                ?? throw new UpstreamException(UpstreamFailure.Unavailable, $"The registry for {image.Registry} wants credentials flock doesn't have for {what}.");
            response = await TrySendAsync(method, uri, authorization, what, cancellationToken);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw status switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.Gone => new UpstreamException(UpstreamFailure.NotFound, $"The registry no longer has {what}."),
            HttpStatusCode.TooManyRequests => new UpstreamException(UpstreamFailure.Unavailable, $"The registry for {image.Registry} is rate limiting flock; set credentials under Providers:oci:Registries:{image.Registry}."),
            _ => new UpstreamException(UpstreamFailure.Unavailable, $"The registry answered {(int)status} for {what}."),
        };
    }

    private async Task<HttpResponseMessage> TrySendAsync(HttpMethod method, Uri uri, AuthenticationHeaderValue? authorization, string what, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(method, uri);
        message.Headers.Authorization = authorization;
        foreach (var type in ManifestTypes)
        {
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(type));
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.Value.Timeout);
            return await clients.CreateClient(HttpClientName).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"The registry didn't answer for {what}.", ex);
        }
    }

    private AuthenticationHeaderValue? Cached(string registry, string scope) =>
        _tokens.TryGetValue((registry, scope), out var cached) && cached.Until > DateTimeOffset.UtcNow
            ? new AuthenticationHeaderValue("Bearer", cached.Token)
            : null;

    /// <summary>Answers a registry's challenge: a bearer token from its token service, or Basic credentials when configured.</summary>
    private async Task<AuthenticationHeaderValue?> AuthorizeAsync(
        string alias, OciRegistry registry, string scope, List<AuthenticationHeaderValue> challenges, CancellationToken cancellationToken)
    {
        var basic = registry.Username is { Length: > 0 } user
            ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{registry.Password}")))
            : null;
        var bearer = challenges.FirstOrDefault(c => string.Equals(c.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase));
        if (bearer is null)
        {
            return challenges.Any(c => string.Equals(c.Scheme, "Basic", StringComparison.OrdinalIgnoreCase)) ? basic : null;
        }

        var parameters = Parameters(bearer.Parameter);
        if (!parameters.TryGetValue("realm", out var realm) || !Uri.TryCreate(realm, UriKind.Absolute, out var realmUri)
            || !(realmUri.Scheme == Uri.UriSchemeHttps || (realmUri.Scheme == Uri.UriSchemeHttp && registry.Url?.Scheme == Uri.UriSchemeHttp)))
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The registry for {alias} sent a token challenge flock won't follow.");
        }

        var query = new List<string>();
        if (parameters.TryGetValue("service", out var service))
        {
            query.Add($"service={Uri.EscapeDataString(service)}");
        }

        query.Add($"scope={Uri.EscapeDataString(scope)}");
        var tokenUri = new UriBuilder(realmUri) { Query = string.Join('&', query) }.Uri;
        using var response = await TrySendAsync(HttpMethod.Get, tokenUri, basic, $"a pull token for {alias}", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"The token service for {alias} answered {(int)response.StatusCode}.");
        }

        JsonNode? body;
        try
        {
            body = await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The token service for {alias} didn't answer with JSON.", ex);
        }

        var token = Text(body?["token"]) ?? Text(body?["access_token"])
            ?? throw new UpstreamException(UpstreamFailure.Invalid, $"The token service for {alias} sent no token.");
        var lifetime = body?["expires_in"] is JsonValue e && e.TryGetValue<int>(out var seconds) && seconds > 0 ? seconds : 60;
        _tokens[(alias, scope)] = (token, DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, lifetime - 10)));
        return new AuthenticationHeaderValue("Bearer", token);
    }

    /// <summary>The parameters of a challenge such as <c>realm="https://auth.docker.io/token",service="registry.docker.io"</c>.</summary>
    internal static Dictionary<string, string> Parameters(string? challenge)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var text = challenge ?? string.Empty;
        var i = 0;
        while (i < text.Length)
        {
            var equals = text.IndexOf('=', i);
            if (equals < 0)
            {
                break;
            }

            var key = text[i..equals].Trim(' ', ',');
            string value;
            if (equals + 1 < text.Length && text[equals + 1] == '"')
            {
                var close = text.IndexOf('"', equals + 2);
                close = close < 0 ? text.Length : close;
                value = text[(equals + 2)..close];
                i = close + 1;
            }
            else
            {
                var comma = text.IndexOf(',', equals + 1);
                comma = comma < 0 ? text.Length : comma;
                value = text[(equals + 1)..comma].Trim();
                i = comma;
            }

            parameters[key] = value;
            while (i < text.Length && (text[i] == ',' || text[i] == ' '))
            {
                i++;
            }
        }

        return parameters;
    }

    private static Uri WithSlash(Uri uri) => uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
}
