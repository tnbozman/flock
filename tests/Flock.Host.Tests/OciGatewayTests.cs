using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>The gate and a recorded Docker Hub, with docker.io/library/hello-world's index approved by digest.</summary>
public sealed class OciGatewayFixture : IAsyncLifetime
{
    public FlockHostFactory Host { get; } = new();

    public static string Integrity(string digest) =>
        "sha256-" + Convert.ToBase64String(Convert.FromHexString(digest["sha256:".Length..]));

    public async Task InitializeAsync()
    {
        _ = Host.Server;
        await Host.RecordAsync("oci", "docker.io/library/hello-world", RecordedUpstream.HelloWorldIndex, PackageState.Approved, Integrity(RecordedUpstream.HelloWorldIndex));

        // Approved, and the registry is down.
        await Host.RecordAsync("oci", "docker.io/acme/flaky", RecordedUpstream.HelloWorldIndex, PackageState.Approved, Integrity(RecordedUpstream.HelloWorldIndex));
        Host.Oci.Status($"/v2/acme/flaky/manifests/{RecordedUpstream.HelloWorldIndex}", HttpStatusCode.ServiceUnavailable);
    }

    public Task DisposeAsync()
    {
        Host.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Sprint 8's demo, kept as a regression test: <c>docker pull</c> of an approved digest works through
/// the gate and an unapproved one fails, with a reason Docker prints. The OCI provider's contract
/// through the real host: an approved image's manifests and layers are served and verified against
/// their digests; a tag works only while it points at an approved digest; upstream errors are 502.
/// </summary>
public sealed class OciGatewayTests(OciGatewayFixture fixture) : IClassFixture<OciGatewayFixture>
{
    private const string Image = "/v2/oci/docker.io/library/hello-world";

    private HttpClient Docker()
    {
        var client = fixture.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"dev:{Token.Value}")));
        return client;
    }

    private readonly Lazy<string> Token = new(() =>
    {
        var developer = fixture.Host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));
        var created = developer.PostAsJsonAsync(new Uri("/api/v1/tokens", UriKind.Relative), new { name = "laptop docker", days = 30 }).GetAwaiter().GetResult();
        return created.Content.ReadFromJsonAsync<JsonElement>().GetAwaiter().GetResult().GetProperty("token").GetString()!;
    });

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static string Sha256(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<JsonElement> Denied(HttpResponseMessage response, HttpStatusCode status, string code, string registryCode)
    {
        Assert.Equal(status, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, body.GetProperty("code").GetString());
        var error = body.GetProperty("errors")[0];
        Assert.Equal(registryCode, error.GetProperty("code").GetString());
        Assert.Equal(body.GetProperty("detail").GetString(), error.GetProperty("message").GetString());
        return body;
    }

    [Fact]
    public async Task Docker_is_asked_for_basic_credentials_only()
    {
        var response = await fixture.Host.CreateClient().GetAsync(Path("/v2/"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Basic", challenge.Scheme);
    }

    [Fact]
    public async Task Docker_login_with_a_personal_token_reaches_a_registry()
    {
        var response = await Docker().GetAsync(Path("/v2/"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("registry/2.0", response.Headers.GetValues("Docker-Distribution-API-Version").Single());
    }

    [Fact]
    public async Task A_wrong_token_is_challenged_as_basic_too()
    {
        var client = fixture.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("dev:flock_not-a-token")));

        var response = await client.GetAsync(Path("/v2/"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Basic", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    [Fact]
    public async Task Docker_pull_of_an_approved_digest_gets_every_manifest_and_layer_verified()
    {
        var client = Docker();

        var index = await client.GetAsync(Path($"{Image}/manifests/{RecordedUpstream.HelloWorldIndex}"));
        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
        Assert.Equal("application/vnd.oci.image.index.v1+json", index.Content.Headers.ContentType!.MediaType);
        Assert.Equal(RecordedUpstream.HelloWorldIndex, index.Headers.GetValues("Docker-Content-Digest").Single());
        Assert.Equal(RecordedUpstream.HelloWorldIndex, Sha256(await index.Content.ReadAsByteArrayAsync()));

        var manifest = await client.GetAsync(Path($"{Image}/manifests/{RecordedUpstream.HelloWorldAmd64}"));
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal(RecordedUpstream.HelloWorldAmd64, Sha256(await manifest.Content.ReadAsByteArrayAsync()));

        foreach (var blob in new[] { RecordedUpstream.HelloWorldConfig, RecordedUpstream.HelloWorldLayer })
        {
            var layer = await client.GetAsync(Path($"{Image}/blobs/{blob}"));
            Assert.Equal(HttpStatusCode.OK, layer.StatusCode);
            Assert.Equal(blob, Sha256(await layer.Content.ReadAsByteArrayAsync()));
        }
    }

    [Fact]
    public async Task A_head_request_resolves_a_manifest_without_sending_it()
    {
        using var head = new HttpRequestMessage(HttpMethod.Head, Path($"{Image}/manifests/latest"));

        var response = await Docker().SendAsync(head);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(RecordedUpstream.HelloWorldIndex, response.Headers.GetValues("Docker-Content-Digest").Single());
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task An_unapproved_digest_is_denied_with_a_reason_docker_prints()
    {
        var other = "sha256:" + new string('a', 64);

        var body = await Denied(await Docker().GetAsync(Path($"{Image}/manifests/{other}")), HttpStatusCode.Forbidden, "gateway.not-approved", "DENIED");

        Assert.Contains($"docker.io/library/hello-world@{other} isn't in the flock", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_layer_outside_every_approved_image_is_denied()
    {
        await Denied(await Docker().GetAsync(Path($"{Image}/blobs/sha256:{new string('b', 64)}")), HttpStatusCode.Forbidden, "gateway.not-approved", "DENIED");
    }

    [Fact]
    public async Task An_image_with_nothing_approved_is_not_in_the_flock()
    {
        var body = await Denied(await Docker().GetAsync(Path("/v2/oci/docker.io/library/busybox/manifests/latest")), HttpStatusCode.NotFound, "gateway.not-in-flock", "NAME_UNKNOWN");

        Assert.Contains("docker.io/library/busybox:latest", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Host.Oci.Requests, r => r.Contains("busybox", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tag_pointing_at_an_approved_digest_pulls()
    {
        var response = await Docker().GetAsync(Path($"{Image}/manifests/latest"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(RecordedUpstream.HelloWorldIndex, Sha256(await response.Content.ReadAsByteArrayAsync()));
    }

    [Fact]
    public async Task A_tag_that_moved_to_an_unapproved_digest_is_denied_and_says_where_it_points()
    {
        var moved = Encoding.UTF8.GetBytes("{\"schemaVersion\":2,\"mediaType\":\"application/vnd.oci.image.index.v1+json\",\"manifests\":[]}");
        fixture.Host.Oci.Route("/v2/library/hello-world/manifests/next", () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(moved) });

        var body = await Denied(await Docker().GetAsync(Path($"{Image}/manifests/next")), HttpStatusCode.Forbidden, "gateway.not-approved", "DENIED");

        Assert.StartsWith($"docker.io/library/hello-world:next points to {Sha256(moved)} upstream, which isn't approved.", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pushes_and_tag_lists_are_not_served()
    {
        await Denied(await Docker().GetAsync(Path($"{Image}/tags/list")), HttpStatusCode.NotFound, "gateway.unsupported", "UNSUPPORTED");
    }

    [Fact]
    public async Task Upstream_failures_are_502_never_an_allow()
    {
        await Denied(await Docker().GetAsync(Path($"/v2/oci/docker.io/acme/flaky/manifests/{RecordedUpstream.HelloWorldIndex}")), HttpStatusCode.BadGateway, "gateway.upstream-unavailable", "UNAVAILABLE");
    }

    [Fact]
    public async Task The_v2_routes_are_only_for_registries()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Docker().GetAsync(Path("/v2/npm/left-pad"))).StatusCode);
    }
}
