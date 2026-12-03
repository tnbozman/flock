using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Flock.Providers.Oci.Tests;

/// <summary>
/// Sprint 8: the OCI provider against a recorded Docker Hub. An approved digest's manifests and layers
/// are served and named by their digests; anything outside an approved image is refused with a reason;
/// a tag is served only while it points at an approved digest; upstream errors are errors, never an allow.
/// </summary>
public sealed class OciProviderTests
{
    private const string HelloWorld = "docker.io/library/hello-world";

    private static readonly ApprovedVersion Index = new(RecordedUpstream.HelloWorldIndex, OciNames.Integrity(RecordedUpstream.HelloWorldIndex));

    private static IEcosystemProvider Provider(RecordedUpstream upstream, Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build();
        var services = new ServiceCollection().AddOciProvider(configuration);
        services.Configure<HttpClientFactoryOptions>(OciProvider.HttpClientName, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = upstream));
        return services.BuildServiceProvider().GetRequiredService<IEcosystemProvider>();
    }

    private static ContentRequest Request(IEcosystemProvider provider, string path) =>
        Assert.IsType<ContentRequest>(provider.Parse(path));

    private static async Task<byte[]> Read(UpstreamArtifact artifact)
    {
        await using (artifact)
        {
            using var buffer = new MemoryStream();
            await artifact.Content.CopyToAsync(buffer);
            return buffer.ToArray();
        }
    }

    private static string Sha256(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public void It_speaks_the_distribution_api()
    {
        var provider = Provider(RecordedUpstream.Oci());

        Assert.Equal("oci", provider.Ecosystem);
        Assert.True(provider.UsesDistributionApi);
    }

    [Fact]
    public async Task An_approved_index_is_served_with_its_digest()
    {
        var provider = Provider(RecordedUpstream.Oci());

        var answer = await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}"), [Index], CancellationToken.None);

        var served = Assert.IsType<ApprovedContent>(answer);
        Assert.Equal(RecordedUpstream.HelloWorldIndex, served.Version);
        Assert.Equal(Index.Integrity, served.Expected);
        Assert.Equal("application/vnd.oci.image.index.v1+json", served.Artifact.ContentType);
        Assert.Equal(RecordedUpstream.HelloWorldIndex, served.Artifact.Headers["Docker-Content-Digest"]);
        Assert.Equal(RecordedUpstream.HelloWorldIndex, Sha256(await Read(served.Artifact)));
    }

    [Fact]
    public async Task A_platform_manifest_and_its_layers_are_served_because_an_approved_index_points_at_them()
    {
        var provider = Provider(RecordedUpstream.Oci());

        var manifest = Assert.IsType<ApprovedContent>(await provider.OpenApprovedContentAsync(
            Request(provider, $"{HelloWorld}/manifests/{RecordedUpstream.HelloWorldAmd64}"), [Index], CancellationToken.None));
        Assert.Equal(RecordedUpstream.HelloWorldIndex, manifest.Version);
        Assert.Equal(RecordedUpstream.HelloWorldAmd64, Sha256(await Read(manifest.Artifact)));

        foreach (var blob in new[] { RecordedUpstream.HelloWorldConfig, RecordedUpstream.HelloWorldLayer })
        {
            var served = Assert.IsType<ApprovedContent>(await provider.OpenApprovedContentAsync(
                Request(provider, $"{HelloWorld}/blobs/{blob}"), [Index], CancellationToken.None));
            Assert.Equal(OciNames.Integrity(blob), served.Expected);
            Assert.Equal(blob, served.Artifact.Headers["Docker-Content-Digest"]);
            Assert.Equal(blob, Sha256(await Read(served.Artifact)));
        }
    }

    [Fact]
    public async Task Content_outside_every_approved_image_is_refused_with_a_reason()
    {
        var provider = Provider(RecordedUpstream.Oci());
        var stranger = "sha256:" + new string('a', 64);

        var blob = Assert.IsType<ContentRefused>(await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/blobs/{stranger}"), [Index], CancellationToken.None));
        Assert.Contains("isn't part of any approved image", blob.Reason, StringComparison.Ordinal);

        var manifest = Assert.IsType<ContentRefused>(await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/manifests/{stranger}"), [Index], CancellationToken.None));
        Assert.Equal(stranger, manifest.Version);
    }

    [Fact]
    public async Task An_unapproved_digest_is_refused_without_reading_it()
    {
        var upstream = RecordedUpstream.Oci();
        var provider = Provider(upstream);

        var answer = await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}"), [], CancellationToken.None);

        Assert.IsType<ContentRefused>(answer);
        Assert.DoesNotContain(upstream.Requests, r => r.Contains("/manifests/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tag_is_served_while_it_points_at_an_approved_digest()
    {
        var provider = Provider(RecordedUpstream.Oci());

        var served = Assert.IsType<ApprovedContent>(await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/manifests/latest"), [Index], CancellationToken.None));

        Assert.Equal(RecordedUpstream.HelloWorldIndex, served.Artifact.Headers["Docker-Content-Digest"]);
    }

    [Fact]
    public async Task A_tag_that_moved_to_an_unapproved_digest_is_refused_and_says_where_it_points()
    {
        var provider = Provider(RecordedUpstream.Oci());
        var older = new ApprovedVersion("sha256:" + new string('b', 64), OciNames.Integrity("sha256:" + new string('b', 64)));

        var refused = Assert.IsType<ContentRefused>(await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/manifests/latest"), [older], CancellationToken.None));

        Assert.Equal(RecordedUpstream.HelloWorldIndex, refused.Version);
        Assert.Contains($"{HelloWorld}:latest points to {RecordedUpstream.HelloWorldIndex}", refused.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_approval_whose_hash_is_not_its_digest_counts_for_nothing()
    {
        var provider = Provider(RecordedUpstream.Oci());
        var forged = new ApprovedVersion(RecordedUpstream.HelloWorldIndex, Integrity.Parse(RecordedUpstream.LeftPad130Integrity));

        var answer = await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}"), [forged], CancellationToken.None);

        Assert.IsType<ContentRefused>(answer);
    }

    [Fact]
    public async Task A_manifest_whose_bytes_do_not_match_its_digest_is_a_mismatch()
    {
        var upstream = RecordedUpstream.Oci()
            .Route($"/v2/library/hello-world/manifests/{RecordedUpstream.HelloWorldIndex}", () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"manifests\":[]}") });
        var provider = Provider(upstream);

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => provider.OpenApprovedContentAsync(
            Request(provider, $"{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}"), [Index], CancellationToken.None));

        Assert.Equal(UpstreamFailure.Mismatch, ex.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, UpstreamFailure.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, UpstreamFailure.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, UpstreamFailure.NotFound)]
    public async Task Upstream_errors_are_errors_never_an_allow(HttpStatusCode status, UpstreamFailure failure)
    {
        var upstream = RecordedUpstream.Oci().Status($"/v2/library/hello-world/manifests/{RecordedUpstream.HelloWorldIndex}", status);
        var provider = Provider(upstream);

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => provider.OpenApprovedContentAsync(
            Request(provider, $"{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}"), [Index], CancellationToken.None));

        Assert.Equal(failure, ex.Failure);
    }

    [Fact]
    public async Task It_asks_the_token_service_once_and_reuses_the_token()
    {
        var upstream = RecordedUpstream.Oci();
        var provider = Provider(upstream);

        foreach (var blob in new[] { RecordedUpstream.HelloWorldConfig, RecordedUpstream.HelloWorldLayer })
        {
            await using var _ = Assert.IsType<ApprovedContent>(await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/blobs/{blob}"), [Index], CancellationToken.None)).Artifact;
        }

        Assert.Single(upstream.Requests, r => r == "/token");
    }

    [Fact]
    public async Task A_token_challenge_pointing_at_plain_http_is_not_followed()
    {
        var upstream = RecordedUpstream.Oci().Route($"/v2/library/hello-world/manifests/{RecordedUpstream.HelloWorldIndex}", () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            response.Headers.WwwAuthenticate.ParseAdd("Bearer realm=\"http://attacker.example/token\"");
            return response;
        });
        var provider = Provider(upstream);

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => provider.OpenApprovedContentAsync(
            Request(provider, $"{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}"), [Index], CancellationToken.None));

        Assert.Equal(UpstreamFailure.Invalid, ex.Failure);
        Assert.DoesNotContain(upstream.Requests, r => r == "/token");
    }

    [Fact]
    public async Task Intake_gets_each_digest_as_its_hash_and_when_the_image_was_built()
    {
        var provider = Provider(RecordedUpstream.Oci());
        var gone = "sha256:" + new string('c', 64);

        var facts = await provider.DescribeVersionsAsync(HelloWorld, [RecordedUpstream.HelloWorldIndex, gone], CancellationToken.None);

        Assert.Equal(OciNames.Integrity(RecordedUpstream.HelloWorldIndex), facts[RecordedUpstream.HelloWorldIndex]!.Integrity);
        Assert.Equal(new DateTimeOffset(2026, 3, 23, 21, 33, 59, TimeSpan.Zero), facts[RecordedUpstream.HelloWorldIndex]!.PublishedAt!.Value.AddTicks(-(facts[RecordedUpstream.HelloWorldIndex]!.PublishedAt!.Value.Ticks % TimeSpan.TicksPerSecond)));
        Assert.Null(facts[gone]);
    }

    [Fact]
    public async Task The_head_count_finds_approved_images_gone_upstream()
    {
        var provider = Provider(RecordedUpstream.Oci());
        var gone = new ApprovedVersion("sha256:" + new string('d', 64), OciNames.Integrity("sha256:" + new string('d', 64)));

        var metadata = await provider.GetMetadataAsync(new MetadataRequest(HelloWorld), [Index, gone], new GatewayContext(new Uri("https://flock.example.com/oci/")), CancellationToken.None);

        Assert.Equal([gone.Version], metadata.MissingUpstream);
        Assert.Empty(metadata.IntegrityMismatches);
        Assert.Equal([RecordedUpstream.HelloWorldIndex], JsonNode.Parse(metadata.Content)!["digests"]!.AsArray().Select(d => d!.GetValue<string>()));
    }

    [Fact]
    public async Task A_registry_can_be_pointed_elsewhere_and_added()
    {
        var upstream = RecordedUpstream.Oci();
        var provider = Provider(upstream, new()
        {
            ["Providers:oci:Registries:docker.io:Url"] = "https://mirror.example.com",
            ["Providers:oci:Registries:registry.test:Url"] = "http://registry.test:5000",
        });

        Assert.IsType<ContentRequest>(provider.Parse($"registry.test/team/app/manifests/{RecordedUpstream.HelloWorldIndex}"));
        await provider.OpenApprovedContentAsync(Request(provider, $"{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}"), [Index], CancellationToken.None);
        Assert.Contains($"/v2/library/hello-world/manifests/{RecordedUpstream.HelloWorldIndex}", upstream.Requests);
    }
}
