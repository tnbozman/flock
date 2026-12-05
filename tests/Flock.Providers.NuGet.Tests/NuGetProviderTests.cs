using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Flock.Providers.NuGet.Tests;

/// <summary>The NuGet provider against recorded answers from nuget.org's v3 API.</summary>
public sealed class NuGetProviderTests
{
    private static readonly Integrity HashCode600 = Integrity.Parse(RecordedUpstream.HashCode600Integrity);
    private static readonly GatewayContext Gate = new(new Uri("https://flock.example.com/nuget/"));

    private static IEcosystemProvider Provider(RecordedUpstream upstream, Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build();
        var services = new ServiceCollection().AddNuGetProvider(configuration);
        services.Configure<HttpClientFactoryOptions>(NuGetProvider.HttpClientName, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = upstream));
        return services.BuildServiceProvider().GetRequiredService<IEcosystemProvider>();
    }

    private static async Task<(string[] Versions, ProviderMetadata Metadata)> Versions(IEcosystemProvider provider, string id, params ApprovedVersion[] approved)
    {
        var result = await provider.GetMetadataAsync(new MetadataRequest(id), approved, Gate, CancellationToken.None);
        var versions = JsonNode.Parse(result.Content)!["versions"]!.AsArray().Select(v => v!.GetValue<string>()).ToArray();
        return (versions, result);
    }

    [Fact]
    public void The_service_index_points_package_managers_back_at_the_gate()
    {
        var provider = Provider(RecordedUpstream.NuGet());

        var request = Assert.IsType<DocumentRequest>(provider.Parse("v3/index.json"));
        var document = provider.GetDocument(request, Gate);

        Assert.NotNull(document);
        Assert.Equal("application/json", document.ContentType);
        var index = JsonNode.Parse(document.Content)!;
        Assert.Equal("3.0.0", index["version"]!.GetValue<string>());
        var resources = index["resources"]!.AsArray();
        var flat = Assert.Single(resources, r => r!["@type"]!.GetValue<string>() == "PackageBaseAddress/3.0.0");
        Assert.Equal("https://flock.example.com/nuget/v3-flatcontainer/", flat!["@id"]!.GetValue<string>());
        Assert.DoesNotContain("nuget.org", Encoding.UTF8.GetString(document.Content), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_approved_versions_are_listed()
    {
        var (versions, metadata) = await Versions(Provider(RecordedUpstream.NuGet()), "microsoft.bcl.hashcode", new ApprovedVersion("6.0.0", HashCode600));

        Assert.Equal("application/json", metadata.ContentType);
        Assert.Equal(["6.0.0"], versions);
        Assert.Empty(metadata.MissingUpstream);
    }

    [Fact]
    public async Task An_approved_version_upstream_no_longer_lists_is_a_lost_sheep()
    {
        var (versions, metadata) = await Versions(Provider(RecordedUpstream.NuGet()), "microsoft.bcl.hashcode",
            new ApprovedVersion("6.0.0", HashCode600), new ApprovedVersion("2.0.0", HashCode600));

        Assert.Equal(["6.0.0"], versions);
        Assert.Equal(["2.0.0"], metadata.MissingUpstream);
    }

    [Fact]
    public async Task An_approved_package_downloads_and_its_bytes_match_the_approved_hash()
    {
        var provider = Provider(RecordedUpstream.NuGet());
        var request = Assert.IsType<ArtifactRequest>(provider.Parse("v3-flatcontainer/microsoft.bcl.hashcode/6.0.0/microsoft.bcl.hashcode.6.0.0.nupkg"));

        var opened = await provider.OpenApprovedArtifactAsync(request, new ApprovedVersion("6.0.0", HashCode600), CancellationToken.None);

        Assert.NotNull(opened);
        Assert.Equal(HashCode600, opened.Expected);
        await using var artifact = opened.Artifact;
        using var buffer = new MemoryStream();
        await artifact.Content.CopyToAsync(buffer);
        Assert.Equal(RecordedUpstream.HashCode600Integrity, RecordedUpstream.Sha512(buffer.ToArray()));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, UpstreamFailure.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, UpstreamFailure.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, UpstreamFailure.NotFound)]
    public async Task Upstream_errors_are_failures_never_an_empty_answer(HttpStatusCode status, UpstreamFailure failure)
    {
        var provider = Provider(RecordedUpstream.NuGet().Status("/v3-flatcontainer/microsoft.bcl.hashcode/index.json", status));

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Versions(provider, "microsoft.bcl.hashcode", new ApprovedVersion("6.0.0", HashCode600)));

        Assert.Equal(failure, ex.Failure);
    }

    [Fact]
    public async Task An_unreachable_upstream_is_unavailable()
    {
        var provider = Provider(RecordedUpstream.NuGet().Throws("/v3-flatcontainer/microsoft.bcl.hashcode/6.0.0/microsoft.bcl.hashcode.6.0.0.nupkg"));

        var ex = await Assert.ThrowsAsync<UpstreamException>(() =>
            provider.OpenArtifactAsync(new ArtifactRequest("microsoft.bcl.hashcode", "6.0.0", "microsoft.bcl.hashcode.6.0.0.nupkg"), CancellationToken.None));

        Assert.Equal(UpstreamFailure.Unavailable, ex.Failure);
    }

    [Fact]
    public async Task A_version_list_that_is_not_json_is_invalid()
    {
        var provider = Provider(RecordedUpstream.NuGet().Route("/v3-flatcontainer/microsoft.bcl.hashcode/index.json",
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>sign in</html>", Encoding.UTF8, "text/html") }));

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Versions(provider, "microsoft.bcl.hashcode", new ApprovedVersion("6.0.0", HashCode600)));

        Assert.Equal(UpstreamFailure.Invalid, ex.Failure);
    }

    [Fact]
    public async Task Upstream_hashes_come_from_the_catalog()
    {
        var hashes = await Provider(RecordedUpstream.NuGet()).GetUpstreamIntegritiesAsync("Microsoft.Bcl.HashCode", ["6.0.0", "9.9.9"], CancellationToken.None);

        Assert.Equal(HashCode600, hashes["6.0.0"]);
        Assert.Null(hashes["9.9.9"]);
    }

    [Fact]
    public async Task Registration_pages_that_are_not_inlined_are_fetched()
    {
        var facts = await Provider(RecordedUpstream.NuGet()).DescribeVersionsAsync("newtonsoft.json", ["13.0.3", "10.0.3"], CancellationToken.None);

        Assert.Equal("sha512-mbJSvHfRxfX3tR/U6n1WU+mWHXswYc+SB/hkOpx8yZZe68hNZGfymJu0cjsaJEkVzCMqePiU6LdIyogqfIn7kg==", facts["13.0.3"]!.Integrity.ToString());
        Assert.Equal("10.0.3", facts["13.0.3"]!.PreviousVersion);
        Assert.Null(facts["10.0.3"]!.PreviousVersion);
        Assert.Equal(new DateTimeOffset(2023, 3, 8, 7, 42, 54, 647, TimeSpan.Zero), facts["13.0.3"]!.PublishedAt);
    }

    [Fact]
    public async Task A_version_without_a_catalog_entry_is_not_upstream()
    {
        var facts = await Provider(RecordedUpstream.NuGet()).DescribeVersionsAsync("microsoft.bcl.hashcode", ["1.1.0", "1.1.1"], CancellationToken.None);

        Assert.Null(facts["1.1.0"]);
        Assert.NotNull(facts["1.1.1"]);
    }

    [Fact]
    public async Task MSBuild_targets_that_run_during_every_build_are_evidence()
    {
        var facts = await Provider(RecordedUpstream.NuGet()).DescribeVersionsAsync("microsoft.sourcelink.github", ["11.0.100"], CancellationToken.None);

        Assert.Contains("build/Microsoft.SourceLink.GitHub.targets: MSBuild runs it during every build", facts["11.0.100"]!.InstallScripts);
        Assert.Contains("buildMultiTargeting/Microsoft.SourceLink.GitHub.props: MSBuild runs it during every build", facts["11.0.100"]!.InstallScripts);
    }

    [Fact]
    public async Task A_plain_library_has_nothing_that_runs_at_build()
    {
        var facts = await Provider(RecordedUpstream.NuGet()).DescribeVersionsAsync("newtonsoft.json", ["13.0.3"], CancellationToken.None);

        Assert.Empty(facts["13.0.3"]!.InstallScripts);
        Assert.Null(facts["13.0.3"]!.ResemblesPopular);
    }

    [Fact]
    public async Task A_catalog_entry_on_another_host_is_refused()
    {
        var registration = JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("nuget", "microsoft.bcl.hashcode.registration.json")))!;
        foreach (var item in registration["items"]![0]!["items"]!.AsArray())
        {
            item!["catalogEntry"]!["@id"] = "https://evil.example.com/leaf.json";
        }

        var provider = Provider(RecordedUpstream.NuGet().Route("/v3/registration5-gz-semver2/microsoft.bcl.hashcode/index.json",
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(registration.ToJsonString(), Encoding.UTF8, "application/json") }));

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => provider.DescribeVersionsAsync("microsoft.bcl.hashcode", ["6.0.0"], CancellationToken.None));

        Assert.Equal(UpstreamFailure.Invalid, ex.Failure);
    }

    [Fact]
    public async Task A_catalog_hash_that_is_not_sha512_is_not_accepted()
    {
        var leaf = JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("nuget", "catalog.microsoft.bcl.hashcode.6.0.0.json")))!;
        leaf["packageHashAlgorithm"] = "MD5";
        leaf["packageHash"] = Convert.ToBase64String(new byte[16]);
        var path = new Uri(leaf["@id"]!.GetValue<string>()).AbsolutePath;
        var provider = Provider(RecordedUpstream.NuGet().Route(path,
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(leaf.ToJsonString(), Encoding.UTF8, "application/json") }));

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => provider.DescribeVersionsAsync("microsoft.bcl.hashcode", ["6.0.0"], CancellationToken.None));

        Assert.Equal(UpstreamFailure.Invalid, ex.Failure);
    }

    [Fact]
    public async Task Upstream_addresses_can_point_at_a_private_feed()
    {
        var upstream = RecordedUpstream.NuGet();
        var provider = Provider(upstream, new()
        {
            ["Providers:nuget:PackageBaseAddress"] = "https://api.nuget.org/v3-flatcontainer",
            ["Providers:nuget:Registrations"] = "https://api.nuget.org/v3/registration5-gz-semver2",
        });

        var (versions, _) = await Versions(provider, "microsoft.bcl.hashcode", new ApprovedVersion("6.0.0", HashCode600));

        Assert.Equal(["6.0.0"], versions);
        Assert.Contains("/v3-flatcontainer/microsoft.bcl.hashcode/index.json", upstream.Requests);
    }

    [Fact]
    public async Task A_versions_package_opens_for_comparing_at_the_catalogs_hash()
    {
        var archive = (await Provider(RecordedUpstream.NuGet()).OpenArchiveAsync("Microsoft.Bcl.HashCode", "1.1.1", null, CancellationToken.None))!;
        await using var artifact = archive.Artifact;
        using var bytes = new MemoryStream();
        await artifact.Content.CopyToAsync(bytes);

        Assert.Equal("microsoft.bcl.hashcode.1.1.1.nupkg", archive.FileName);
        Assert.Equal(ArchiveFormat.Zip, archive.Format);
        Assert.True(archive.Expected.Matches(System.Security.Cryptography.SHA512.HashData(bytes.ToArray())));
        var changed = await Assert.ThrowsAsync<UpstreamException>(() =>
            Provider(RecordedUpstream.NuGet()).OpenArchiveAsync("Microsoft.Bcl.HashCode", "6.0.0", new ApprovedVersion("6.0.0", Integrity.FromDigest("sha512", new byte[64])), CancellationToken.None));
        Assert.Equal(UpstreamFailure.Mismatch, changed.Failure);
    }
}
