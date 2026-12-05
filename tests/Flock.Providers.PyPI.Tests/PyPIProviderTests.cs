using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Flock.Providers.PyPI.Tests;

/// <summary>The PyPI provider against recorded answers from pypi.org's Simple Repository API.</summary>
public sealed class PyPIProviderTests
{
    private const string Json = "application/vnd.pypi.simple.v1+json";
    private static readonly Integrity Six1170 = PyPIProject.Digest([RecordedUpstream.Six1170WheelSha256, RecordedUpstream.Six1170SdistSha256]);
    private static readonly GatewayContext Gate = new(new Uri("https://flock.example.com/pypi/"), Json);

    private static IEcosystemProvider Provider(RecordedUpstream upstream, Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build();
        var services = new ServiceCollection().AddPyPIProvider(configuration);
        foreach (var name in new[] { PyPIProvider.HttpClientName, PyPIProvider.FilesHttpClientName })
        {
            services.Configure<HttpClientFactoryOptions>(name, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = upstream));
        }

        return services.BuildServiceProvider().GetRequiredService<IEcosystemProvider>();
    }

    private static async Task<(JsonObject Page, ProviderMetadata Metadata)> Page(IEcosystemProvider provider, string name, params ApprovedVersion[] approved)
    {
        var result = await provider.GetMetadataAsync(new MetadataRequest(name), approved, Gate, CancellationToken.None);
        return ((JsonObject)JsonNode.Parse(result.Content)!, result);
    }

    [Fact]
    public async Task Only_approved_releases_are_listed_with_files_through_the_gate()
    {
        var (page, metadata) = await Page(Provider(RecordedUpstream.PyPI()), "six", new ApprovedVersion("1.17.0", Six1170));

        Assert.Equal(Json, metadata.ContentType);
        Assert.Equal(["1.17.0"], page["versions"]!.AsArray().Select(v => v!.GetValue<string>()));
        var files = page["files"]!.AsArray().Select(f => f!.AsObject()).ToList();
        Assert.Equal(["six-1.17.0-py2.py3-none-any.whl", "six-1.17.0.tar.gz"], files.Select(f => f["filename"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        var wheel = files.Single(f => f["filename"]!.GetValue<string>().EndsWith(".whl", StringComparison.Ordinal));
        Assert.Equal("https://flock.example.com/pypi/files/six/1.17.0/six-1.17.0-py2.py3-none-any.whl", wheel["url"]!.GetValue<string>());
        Assert.Equal(RecordedUpstream.Six1170WheelSha256, wheel["hashes"]!["sha256"]!.GetValue<string>());
        Assert.False(wheel["core-metadata"]!.GetValue<bool>());
        Assert.DoesNotContain("pythonhosted", metadata.Content.Select(b => (char)b).ToArray().AsSpan().ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clients_that_do_not_ask_for_json_get_the_html_page()
    {
        var provider = Provider(RecordedUpstream.PyPI());

        var result = await provider.GetMetadataAsync(new MetadataRequest("six"), [new ApprovedVersion("1.17.0", Six1170)], Gate with { Accept = "text/html" }, CancellationToken.None);

        var html = Encoding.UTF8.GetString(result.Content);
        Assert.StartsWith("text/html", result.ContentType, StringComparison.Ordinal);
        Assert.Contains($"href=\"https://flock.example.com/pypi/files/six/1.17.0/six-1.17.0-py2.py3-none-any.whl#sha256={RecordedUpstream.Six1170WheelSha256}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("1.16.0", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unapproved_release_is_absent()
    {
        var (page, _) = await Page(Provider(RecordedUpstream.PyPI()), "six", new ApprovedVersion("1.17.0", Six1170));

        Assert.DoesNotContain(page["files"]!.AsArray(), f => f!["filename"]!.GetValue<string>().Contains("1.16.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_release_whose_files_changed_upstream_is_hidden_and_reported()
    {
        var wrong = PyPIProject.Digest([RecordedUpstream.Six1170WheelSha256, new string('0', 64)]);

        var (page, metadata) = await Page(Provider(RecordedUpstream.PyPI()), "six", new ApprovedVersion("1.17.0", wrong));

        Assert.Equal(["1.17.0"], metadata.IntegrityMismatches);
        Assert.Empty(page["files"]!.AsArray());
    }

    [Fact]
    public async Task Files_added_upstream_after_approval_are_not_served_until_asked_for()
    {
        // Approved when only the wheel was there; the sdist came later.
        var wheelOnly = PyPIProject.Digest([RecordedUpstream.Six1170WheelSha256]);
        var upstream = RecordedUpstream.PyPI().Route("/simple/six/", () =>
        {
            var page = JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("pypi", "six.json")))!.AsObject();
            var sdist = page["files"]!.AsArray().Single(f => f!["filename"]!.GetValue<string>() == "six-1.17.0.tar.gz")!;
            sdist["upload-time"] = "2026-11-30T12:00:00Z";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page.ToJsonString(), Encoding.UTF8, "application/json") };
        });
        var provider = Provider(upstream);

        var (page, metadata) = await Page(provider, "six", new ApprovedVersion("1.17.0", wheelOnly));

        Assert.Empty(metadata.IntegrityMismatches);
        Assert.Equal(["six-1.17.0-py2.py3-none-any.whl"], page["files"]!.AsArray().Select(f => f!["filename"]!.GetValue<string>()));
        var sdist = await provider.OpenApprovedArtifactAsync(new ArtifactRequest("six", "1.17.0", "six-1.17.0.tar.gz"), new ApprovedVersion("1.17.0", wheelOnly), CancellationToken.None);
        Assert.Null(sdist);
    }

    [Theory]
    [InlineData("deprecated", "Use six's successor.", "deprecated: Use six's successor.")]
    [InlineData("archived", null, "archived: its maintainers will publish no more releases")]
    public async Task A_project_its_maintainers_marked_deprecated_or_archived_reports_every_approved_release(string status, string? reason, string expected)
    {
        var page = JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("pypi", "six.json")))!.AsObject();
        page["project-status"] = new JsonObject { ["status"] = status, ["reason"] = reason };
        var upstream = new RecordedUpstream().Route("/simple/six/", () => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(page.ToJsonString(), System.Text.Encoding.UTF8, "application/vnd.pypi.simple.v1+json"),
        });

        var (_, metadata) = await Page(Provider(upstream), "six", new ApprovedVersion("1.17.0", Six1170));

        Assert.Equal(expected, metadata.Deprecated["1.17.0"]);
    }

    [Fact]
    public async Task An_active_project_reports_nothing_deprecated()
    {
        var (_, metadata) = await Page(Provider(RecordedUpstream.PyPI()), "six", new ApprovedVersion("1.17.0", Six1170));

        Assert.Empty(metadata.Deprecated);
    }

    [Fact]
    public async Task A_yanked_release_is_a_lost_sheep()
    {
        var requests = JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("pypi", "requests.json")))!["files"]!.AsArray()
            .Where(f => f!["filename"]!.GetValue<string>().StartsWith("requests-2.32.0", StringComparison.Ordinal))
            .Select(f => f!["hashes"]!["sha256"]!.GetValue<string>());

        var (page, metadata) = await Page(Provider(RecordedUpstream.PyPI()), "requests", new ApprovedVersion("2.32.0", PyPIProject.Digest(requests)));

        Assert.Equal(["2.32.0"], metadata.MissingUpstream);
        Assert.Empty(page["files"]!.AsArray());
    }

    [Fact]
    public async Task An_approved_release_deleted_upstream_is_a_lost_sheep()
    {
        var (_, metadata) = await Page(Provider(RecordedUpstream.PyPI()), "six", new ApprovedVersion("1.0.0", Six1170));

        Assert.Equal(["1.0.0"], metadata.MissingUpstream);
    }

    [Fact]
    public async Task An_approved_file_downloads_and_must_match_its_own_listed_hash()
    {
        var provider = Provider(RecordedUpstream.PyPI());

        var opened = await provider.OpenApprovedArtifactAsync(
            new ArtifactRequest("six", "1.17.0", "six-1.17.0-py2.py3-none-any.whl"), new ApprovedVersion("1.17.0", Six1170), CancellationToken.None);

        Assert.NotNull(opened);
        await using var artifact = opened.Artifact;
        using var buffer = new MemoryStream();
        await artifact.Content.CopyToAsync(buffer);
        Assert.Equal("sha256-" + Convert.ToBase64String(Convert.FromHexString(RecordedUpstream.Six1170WheelSha256)), opened.Expected.ToString());
        Assert.True(opened.Expected.Matches(SHA256.HashData(buffer.ToArray())));
    }

    [Fact]
    public async Task A_download_is_refused_as_a_mismatch_when_the_release_changed()
    {
        var wrong = PyPIProject.Digest([new string('1', 64)]);

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Provider(RecordedUpstream.PyPI()).OpenApprovedArtifactAsync(
            new ArtifactRequest("six", "1.17.0", "six-1.17.0-py2.py3-none-any.whl"), new ApprovedVersion("1.17.0", wrong), CancellationToken.None));

        Assert.Equal(UpstreamFailure.Mismatch, ex.Failure);
    }

    [Fact]
    public async Task A_file_link_to_another_host_is_never_followed()
    {
        var upstream = RecordedUpstream.PyPI().Route("/simple/six/", () =>
        {
            var page = File.ReadAllText(RecordedUpstream.Fixture("pypi", "six.json")).Replace("files.pythonhosted.org", "evil.example.com", StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page, Encoding.UTF8, "application/json") };
        });

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Provider(upstream).OpenApprovedArtifactAsync(
            new ArtifactRequest("six", "1.17.0", "six-1.17.0-py2.py3-none-any.whl"), new ApprovedVersion("1.17.0", Six1170), CancellationToken.None));

        Assert.Equal(UpstreamFailure.Invalid, ex.Failure);
        Assert.DoesNotContain(upstream.Requests, r => r.Contains("packages", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, UpstreamFailure.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, UpstreamFailure.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, UpstreamFailure.NotFound)]
    public async Task Upstream_failures_are_reported_never_swallowed(HttpStatusCode status, UpstreamFailure failure)
    {
        var upstream = RecordedUpstream.PyPI().Status("/simple/six/", status);

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Provider(upstream).GetMetadataAsync(
            new MetadataRequest("six"), [new ApprovedVersion("1.17.0", Six1170)], Gate, CancellationToken.None));

        Assert.Equal(failure, ex.Failure);
    }

    [Fact]
    public async Task An_index_that_only_speaks_html_is_refused()
    {
        var upstream = RecordedUpstream.PyPI().Route("/simple/six/", () =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") });

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Provider(upstream).GetMetadataAsync(
            new MetadataRequest("six"), [new ApprovedVersion("1.17.0", Six1170)], Gate, CancellationToken.None));

        Assert.Equal(UpstreamFailure.Invalid, ex.Failure);
    }

    [Fact]
    public async Task Describing_releases_gives_the_release_digest_and_the_vet_check_evidence()
    {
        var facts = await Provider(RecordedUpstream.PyPI()).DescribeVersionsAsync("six", ["1.17.0", "1.4.1", "9.9.9"], CancellationToken.None);

        Assert.Equal(Six1170, facts["1.17.0"]!.Integrity);
        Assert.Equal("1.16.0", facts["1.17.0"]!.PreviousVersion);
        Assert.Empty(facts["1.17.0"]!.InstallScripts);
        Assert.Equal(new DateTimeOffset(2024, 12, 4, 17, 35, 26, TimeSpan.Zero), facts["1.17.0"]!.PublishedAt!.Value.AddTicks(-(facts["1.17.0"]!.PublishedAt!.Value.Ticks % TimeSpan.TicksPerSecond)));
        Assert.Equal([PyPIVersionFacts.BuildFromSource], facts["1.4.1"]!.InstallScripts);
        Assert.Null(facts["9.9.9"]);
    }

    [Fact]
    public async Task A_yanked_release_has_no_upstream_hash_so_it_can_not_join()
    {
        var hashes = await Provider(RecordedUpstream.PyPI()).GetUpstreamIntegritiesAsync("Requests", ["2.32.0", "2.32.3"], CancellationToken.None);

        Assert.Null(hashes["2.32.0"]);
        Assert.NotNull(hashes["2.32.3"]);
    }

    [Fact]
    public async Task A_release_is_compared_by_its_sdist_which_holds_the_code_that_runs_at_install()
    {
        var archive = (await Provider(RecordedUpstream.PyPI()).OpenArchiveAsync("six", "1.16.0", null, CancellationToken.None))!;
        await using var artifact = archive.Artifact;
        using var bytes = new MemoryStream();
        await artifact.Content.CopyToAsync(bytes);

        Assert.Equal("six-1.16.0.tar.gz", archive.FileName);
        Assert.Equal(ArchiveFormat.TarGzip, archive.Format);
        Assert.Equal("sha256", archive.Expected.Algorithm);
        Assert.True(archive.Expected.Matches(System.Security.Cryptography.SHA256.HashData(bytes.ToArray())));
    }

    [Fact]
    public async Task A_release_whose_files_no_longer_match_its_approval_isnt_opened()
    {
        var error = await Assert.ThrowsAsync<UpstreamException>(() =>
            Provider(RecordedUpstream.PyPI()).OpenArchiveAsync("six", "1.17.0", new ApprovedVersion("1.17.0", Integrity.FromDigest("sha256", new byte[32])), CancellationToken.None));

        Assert.Equal(UpstreamFailure.Mismatch, error.Failure);
    }
}
