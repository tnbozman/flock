using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Flock.Providers.Npm.Tests;

/// <summary>The npm provider against recorded registry answers.</summary>
public sealed class NpmProviderTests
{
    private static readonly Integrity LeftPad130 = Integrity.Parse(RecordedUpstream.LeftPad130Integrity);
    private static readonly GatewayContext Gate = new(new Uri("https://flock.example.com/npm/"));

    private static IEcosystemProvider Provider(RecordedUpstream upstream)
    {
        var services = new ServiceCollection().AddNpmProvider(new ConfigurationBuilder().Build());
        services.Configure<HttpClientFactoryOptions>(NpmProvider.HttpClientName, o =>
            o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = upstream));
        return services.BuildServiceProvider().GetRequiredService<IEcosystemProvider>();
    }

    private static async Task<JsonObject> Metadata(IEcosystemProvider provider, string name, params ApprovedVersion[] approved)
    {
        var result = await provider.GetMetadataAsync(new MetadataRequest(name), approved, Gate, CancellationToken.None);
        return (JsonObject)JsonNode.Parse(result.Content)!;
    }

    [Fact]
    public async Task An_approved_version_its_maintainers_deprecated_is_reported_with_their_message()
    {
        var types = Integrity.Strongest(JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("npm", "types-node.json")))!["versions"]!["22.2.0"]!["dist"]!["integrity"]!.GetValue<string>())!;

        var leftPad = await Provider(RecordedUpstream.Npm()).GetMetadataAsync(new MetadataRequest("left-pad"), [new ApprovedVersion("1.3.0", LeftPad130)], Gate, CancellationToken.None);
        var node = await Provider(RecordedUpstream.Npm()).GetMetadataAsync(new MetadataRequest("@types/node"), [new ApprovedVersion("22.2.0", types)], Gate, CancellationToken.None);

        Assert.Equal("use String.prototype.padStart()", leftPad.Deprecated["1.3.0"]);
        Assert.Empty(node.Deprecated);
    }

    [Fact]
    public async Task Only_approved_versions_are_visible()
    {
        var doc = await Metadata(Provider(RecordedUpstream.Npm()), "left-pad", new ApprovedVersion("1.3.0", LeftPad130));

        var versions = doc["versions"]!.AsObject().Select(v => v.Key);
        Assert.Equal(["1.3.0"], versions);
        Assert.Equal("1.3.0", doc["dist-tags"]!["latest"]!.GetValue<string>());
        Assert.Equal(["1.3.0", "created", "modified"], doc["time"]!.AsObject().Select(t => t.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Tarballs_point_back_through_the_gate()
    {
        var doc = await Metadata(Provider(RecordedUpstream.Npm()), "left-pad", new ApprovedVersion("1.3.0", LeftPad130));

        var dist = doc["versions"]!["1.3.0"]!["dist"]!;
        Assert.Equal("https://flock.example.com/npm/left-pad/-/left-pad-1.3.0.tgz", dist["tarball"]!.GetValue<string>());
        Assert.Equal(RecordedUpstream.LeftPad130Integrity, dist["integrity"]!.GetValue<string>());
    }

    [Fact]
    public async Task Scoped_packages_keep_their_scope_in_tarball_links()
    {
        var upstream = JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("npm", "types-node.json")))!;
        var integrity = Integrity.Parse(upstream["versions"]!["22.1.0"]!["dist"]!["integrity"]!.GetValue<string>());

        var doc = await Metadata(Provider(RecordedUpstream.Npm()), "@types/node", new ApprovedVersion("22.1.0", integrity));

        Assert.Equal(
            "https://flock.example.com/npm/@types/node/-/node-22.1.0.tgz",
            doc["versions"]!["22.1.0"]!["dist"]!["tarball"]!.GetValue<string>());
        Assert.Equal("22.1.0", doc["dist-tags"]!["latest"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_approved_version_whose_upstream_hash_changed_is_hidden_and_reported()
    {
        var wrong = Integrity.Parse(RecordedUpstream.Sha512(Encoding.UTF8.GetBytes("something else")));

        var result = await Provider(RecordedUpstream.Npm()).GetMetadataAsync(
            new MetadataRequest("left-pad"), [new ApprovedVersion("1.3.0", wrong)], Gate, CancellationToken.None);

        Assert.Equal(["1.3.0"], result.IntegrityMismatches);
        Assert.Empty(JsonNode.Parse(result.Content)!["versions"]!.AsObject());
    }

    [Fact]
    public async Task An_approved_version_gone_upstream_is_a_lost_sheep()
    {
        var result = await Provider(RecordedUpstream.Npm()).GetMetadataAsync(
            new MetadataRequest("left-pad"),
            [new ApprovedVersion("1.3.0", LeftPad130), new ApprovedVersion("9.9.9", LeftPad130)],
            Gate,
            CancellationToken.None);

        Assert.Equal(["9.9.9"], result.MissingUpstream);
    }

    [Fact]
    public async Task A_version_document_is_cut_from_the_filtered_packument()
    {
        var result = await Provider(RecordedUpstream.Npm()).GetMetadataAsync(
            new MetadataRequest("left-pad", "1.3.0"), [new ApprovedVersion("1.3.0", LeftPad130)], Gate, CancellationToken.None);

        var doc = JsonNode.Parse(result.Content)!;
        Assert.Equal("1.3.0", doc["version"]!.GetValue<string>());
        Assert.StartsWith("https://flock.example.com/npm/", doc["dist"]!["tarball"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tarballs_stream_from_upstream()
    {
        await using var artifact = await Provider(RecordedUpstream.Npm()).OpenArtifactAsync(
            new ArtifactRequest("left-pad", "1.3.0", "left-pad-1.3.0.tgz"), CancellationToken.None);
        using var copy = new MemoryStream();
        await artifact.Content.CopyToAsync(copy);

        Assert.Equal(RecordedUpstream.LeftPad130Integrity, RecordedUpstream.Sha512(copy.ToArray()));
    }

    public static TheoryData<string, UpstreamFailure> Failures() => new()
    {
        { "500", UpstreamFailure.Unavailable },
        { "503", UpstreamFailure.Unavailable },
        { "404", UpstreamFailure.NotFound },
        { "throws", UpstreamFailure.Unavailable },
        { "garbage", UpstreamFailure.Invalid },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Upstream_failures_are_reported_never_hidden(string how, UpstreamFailure expected)
    {
        var upstream = how switch
        {
            "throws" => new RecordedUpstream().Throws("/left-pad"),
            "garbage" => new RecordedUpstream().Route("/left-pad", () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") }),
            _ => new RecordedUpstream().Status("/left-pad", (HttpStatusCode)int.Parse(how, System.Globalization.CultureInfo.InvariantCulture)),
        };

        var ex = await Assert.ThrowsAsync<UpstreamException>(() =>
            Provider(upstream).GetMetadataAsync(new MetadataRequest("left-pad"), [new ApprovedVersion("1.3.0", LeftPad130)], Gate, CancellationToken.None));

        Assert.Equal(expected, ex.Failure);
    }

    [Fact]
    public async Task Upstream_integrities_come_from_one_packument_fetch()
    {
        var upstream = RecordedUpstream.Npm();

        var hashes = await Provider(upstream).GetUpstreamIntegritiesAsync("left-pad", ["1.3.0", "1.2.0", "9.9.9"], CancellationToken.None);

        Assert.Equal(RecordedUpstream.LeftPad130Integrity, hashes["1.3.0"]!.ToString());
        Assert.StartsWith("sha512-OQadpCyF", hashes["1.2.0"]!.ToString(), StringComparison.Ordinal);
        Assert.Null(hashes["9.9.9"]);
        Assert.Single(upstream.Requests, "/left-pad");
    }

    [Fact]
    public async Task Upstream_integrities_for_a_scoped_package()
    {
        var hashes = await Provider(RecordedUpstream.Npm()).GetUpstreamIntegritiesAsync("@types/node", ["22.2.0"], CancellationToken.None);

        Assert.StartsWith("sha512-bm6EG6", hashes["22.2.0"]!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Upstream_integrities_never_hide_an_upstream_failure()
    {
        var down = new RecordedUpstream().Status("/left-pad", HttpStatusCode.BadGateway);

        var ex = await Assert.ThrowsAsync<UpstreamException>(() =>
            Provider(down).GetUpstreamIntegritiesAsync("left-pad", ["1.3.0"], CancellationToken.None));

        Assert.Equal(UpstreamFailure.Unavailable, ex.Failure);
    }

    [Fact]
    public async Task A_versions_tarball_opens_for_comparing_with_the_hash_upstream_publishes()
    {
        var archive = (await Provider(RecordedUpstream.Npm()).OpenArchiveAsync("left-pad", "1.2.0", null, CancellationToken.None))!;
        await using var artifact = archive.Artifact;

        Assert.Equal("left-pad-1.2.0.tgz", archive.FileName);
        Assert.Equal(ArchiveFormat.TarGzip, archive.Format);
        using var bytes = new MemoryStream();
        await artifact.Content.CopyToAsync(bytes);
        Assert.True(archive.Expected.Matches(System.Security.Cryptography.SHA512.HashData(bytes.ToArray())));
    }

    [Fact]
    public async Task An_approved_version_opens_only_while_upstream_still_matches_its_approval()
    {
        var approved = await Provider(RecordedUpstream.Npm()).OpenArchiveAsync("left-pad", "1.3.0", new ApprovedVersion("1.3.0", LeftPad130), CancellationToken.None);
        await approved!.Artifact.DisposeAsync();
        var changed = await Assert.ThrowsAsync<UpstreamException>(() =>
            Provider(RecordedUpstream.Npm()).OpenArchiveAsync("left-pad", "1.3.0", new ApprovedVersion("1.3.0", Integrity.FromDigest("sha512", new byte[64])), CancellationToken.None));
        var missing = await Assert.ThrowsAsync<UpstreamException>(() => Provider(RecordedUpstream.Npm()).OpenArchiveAsync("left-pad", "9.9.9", null, CancellationToken.None));

        Assert.Equal(LeftPad130, approved.Expected);
        Assert.Equal(UpstreamFailure.Mismatch, changed.Failure);
        Assert.Equal(UpstreamFailure.NotFound, missing.Failure);
    }
}
