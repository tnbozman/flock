using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Flock.Providers.Maven.Tests;

/// <summary>The Maven provider against recorded answers from Maven Central.</summary>
public sealed class MavenProviderTests
{
    private const string Slf4j = "org.slf4j/slf4j-api";
    private const string Jspecify = "org.jspecify/jspecify";
    private static readonly GatewayContext Gate = new(new Uri("https://flock.example.com/maven/"));

    private static IEcosystemProvider Provider(RecordedUpstream upstream)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Providers:maven:Upstream"] = "https://repo1.maven.org/maven2/",
        }).Build();
        var services = new ServiceCollection().AddMavenProvider(configuration);
        services.Configure<HttpClientFactoryOptions>(MavenProvider.HttpClientName, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = upstream));
        return services.BuildServiceProvider().GetRequiredService<IEcosystemProvider>();
    }

    private static async Task<VersionFacts> Describe(IEcosystemProvider provider, string name, string version) =>
        (await provider.DescribeVersionsAsync(name, [version], CancellationToken.None))[version]!;

    private static async Task<ApprovedVersion> Approved(string name, string version)
    {
        var facts = await Describe(Provider(RecordedUpstream.Maven()), name, version);
        return new ApprovedVersion(version, facts.Integrity) { Files = facts.Files!.Text };
    }

    private static string Sha1Of(string path) => File.ReadAllText(RecordedUpstream.Fixture(["maven", .. (path + ".sha1").Split('/')])).Trim();

    [Fact]
    public async Task A_version_is_described_by_hashing_its_pom_and_jar_itself()
    {
        var facts = await Describe(Provider(RecordedUpstream.Maven()), Slf4j, "2.0.9");

        var files = facts.Files!.Files;
        Assert.Equal(["slf4j-api-2.0.9.jar", "slf4j-api-2.0.9.pom"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(RecordedUpstream.MavenSha256("org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar"), files["slf4j-api-2.0.9.jar"].Sha256);
        Assert.Equal(Sha1Of("org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar"), files["slf4j-api-2.0.9.jar"].Sha1);
        Assert.Equal(facts.Files.Digest, facts.Integrity);
        Assert.Equal("sha256", facts.Integrity.Algorithm);
        Assert.Equal("2.0.8", facts.PreviousVersion);
        Assert.Equal(RecordedUpstream.MavenPublished, facts.PublishedAt);
        Assert.Empty(facts.InstallScripts);
    }

    [Fact]
    public async Task A_gradle_module_brings_in_every_file_it_lists_and_its_hashes_are_checked()
    {
        var facts = await Describe(Provider(RecordedUpstream.Maven()), Jspecify, "1.0.0");

        Assert.Equal(
            ["jspecify-1.0.0-javadoc.jar", "jspecify-1.0.0-sources.jar", "jspecify-1.0.0.jar", "jspecify-1.0.0.module", "jspecify-1.0.0.pom"],
            facts.Files!.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("1fad6e6be7557781e4d33729d49ae1cdc8fdda6fe477bb0cc68ce351eafdfbab", facts.Files.Files["jspecify-1.0.0.jar"].Sha256);
        Assert.Equal("0.3.0", facts.PreviousVersion);
    }

    [Fact]
    public async Task A_parent_pom_is_a_version_of_one_file()
    {
        var facts = await Describe(Provider(RecordedUpstream.Maven()), "org.slf4j/slf4j-parent", "2.0.9");

        Assert.Equal(["slf4j-parent-2.0.9.pom"], facts.Files!.Files.Keys);
    }

    [Fact]
    public async Task A_version_upstream_does_not_have_is_null()
    {
        var facts = await Provider(RecordedUpstream.Maven()).DescribeVersionsAsync(Slf4j, ["2.0.10", "1.0-SNAPSHOT"], CancellationToken.None);

        Assert.Null(facts["2.0.10"]);
        Assert.Null(facts["1.0-SNAPSHOT"]);
    }

    [Fact]
    public async Task Bytes_that_disagree_with_the_repository_checksum_can_not_be_approved()
    {
        var upstream = RecordedUpstream.Maven().Bytes("/maven2/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar", Encoding.UTF8.GetBytes("not the jar"));

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Describe(Provider(upstream), Slf4j, "2.0.9"));

        Assert.Equal(UpstreamFailure.Invalid, ex.Failure);
        Assert.Contains("sha1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_that_disagrees_with_its_gradle_module_can_not_be_approved()
    {
        var sources = "/maven2/org/jspecify/jspecify/1.0.0/jspecify-1.0.0-sources.jar";
        var upstream = RecordedUpstream.Maven().Bytes(sources, [1, 2, 3]).Status(sources + ".sha1", HttpStatusCode.NotFound);

        var ex = await Assert.ThrowsAsync<UpstreamException>(() => Describe(Provider(upstream), Jspecify, "1.0.0"));

        Assert.Contains("Gradle module", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metadata_lists_only_approved_versions()
    {
        var approved = await Approved(Slf4j, "2.0.9");

        var metadata = await Provider(RecordedUpstream.Maven()).GetMetadataAsync(new MetadataRequest(Slf4j), [approved], Gate, CancellationToken.None);

        var xml = XDocument.Parse(Encoding.UTF8.GetString(metadata.Content));
        Assert.Equal("application/xml", metadata.ContentType);
        Assert.Equal(["2.0.9"], xml.Descendants("version").Select(v => v.Value));
        Assert.Equal("2.0.9", xml.Descendants("latest").Single().Value);
        Assert.Equal("2.0.9", xml.Descendants("release").Single().Value);
        Assert.Equal("org.slf4j", xml.Root!.Element("groupId")!.Value);
        Assert.Empty(metadata.MissingUpstream);
        Assert.DoesNotContain("2.0.16", Encoding.UTF8.GetString(metadata.Content), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_metadata_checksum_is_of_the_filtered_metadata()
    {
        var approved = await Approved(Slf4j, "2.0.9");
        var provider = Provider(RecordedUpstream.Maven());

        var metadata = await provider.GetMetadataAsync(new MetadataRequest(Slf4j), [approved], Gate, CancellationToken.None);
        var sha1 = await provider.GetMetadataAsync(new MetadataRequest(Slf4j) { Checksum = "sha1" }, [approved], Gate, CancellationToken.None);

#pragma warning disable CA5350 // What Maven clients check.
        Assert.Equal(Convert.ToHexStringLower(SHA1.HashData(metadata.Content)), Encoding.ASCII.GetString(sha1.Content));
#pragma warning restore CA5350
    }

    [Fact]
    public async Task An_approved_version_gone_upstream_is_a_lost_sheep()
    {
        var approved = new ApprovedVersion("2.0.5", FileManifest.Create([new ManifestFile("slf4j-api-2.0.5.pom", new string('a', 64), new string('b', 40))]).Digest);

        var metadata = await Provider(RecordedUpstream.Maven()).GetMetadataAsync(new MetadataRequest(Slf4j), [approved], Gate, CancellationToken.None);

        Assert.Equal(["2.0.5"], metadata.MissingUpstream);
    }

    [Fact]
    public async Task A_version_left_out_of_upstream_metadata_but_still_there_is_served()
    {
        var approved = await Approved(Slf4j, "2.0.9");
        var upstream = RecordedUpstream.Maven().Status("/maven2/org/slf4j/slf4j-api/maven-metadata.xml", HttpStatusCode.NotFound);

        var metadata = await Provider(upstream).GetMetadataAsync(new MetadataRequest(Slf4j), [approved], Gate, CancellationToken.None);

        Assert.Empty(metadata.MissingUpstream);
        Assert.Contains("<version>2.0.9</version>", Encoding.UTF8.GetString(metadata.Content), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_approved_file_streams_with_its_own_sha256_expected()
    {
        var approved = await Approved(Slf4j, "2.0.9");

        var opened = await Provider(RecordedUpstream.Maven()).OpenApprovedArtifactAsync(new ArtifactRequest(Slf4j, "2.0.9", "slf4j-api-2.0.9.jar"), approved, CancellationToken.None);

        await using var artifact = opened!.Artifact;
        using var copy = new MemoryStream();
        await artifact.Content.CopyToAsync(copy);
        Assert.Equal(RecordedUpstream.MavenSha256("org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar"), Convert.ToHexStringLower(opened.Expected.Digest.Span));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(copy.ToArray())), Convert.ToHexStringLower(opened.Expected.Digest.Span));
        Assert.Equal("application/java-archive", artifact.ContentType);
    }

    [Fact]
    public async Task Checksum_files_are_written_from_the_recorded_hashes()
    {
        var approved = await Approved(Slf4j, "2.0.9");
        var upstream = RecordedUpstream.Maven();

        var opened = await Provider(upstream).OpenApprovedArtifactAsync(new ArtifactRequest(Slf4j, "2.0.9", "slf4j-api-2.0.9.pom.sha1"), approved, CancellationToken.None);

        await using var artifact = opened!.Artifact;
        using var reader = new StreamReader(artifact.Content);
        Assert.Equal(Sha1Of("org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.pom"), await reader.ReadToEndAsync());
        Assert.DoesNotContain(upstream.Requests, r => r.EndsWith(".pom.sha1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_that_was_not_approved_with_the_version_is_not_served()
    {
        var approved = await Approved(Slf4j, "2.0.9");

        var opened = await Provider(RecordedUpstream.Maven()).OpenApprovedArtifactAsync(new ArtifactRequest(Slf4j, "2.0.9", "slf4j-api-2.0.9-sources.jar"), approved, CancellationToken.None);

        Assert.Null(opened);
    }

    [Fact]
    public async Task A_manifest_that_does_not_hash_to_the_approval_is_no_approval()
    {
        var approved = await Approved(Slf4j, "2.0.9");
        var tampered = approved with { Files = approved.Files!.Replace(RecordedUpstream.MavenSha256("org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar"), new string('0', 64), StringComparison.Ordinal) };

        var ex = await Assert.ThrowsAsync<UpstreamException>(() =>
            Provider(RecordedUpstream.Maven()).OpenApprovedArtifactAsync(new ArtifactRequest(Slf4j, "2.0.9", "slf4j-api-2.0.9.jar"), tampered, CancellationToken.None));

        Assert.Equal(UpstreamFailure.Mismatch, ex.Failure);
    }

    [Fact]
    public async Task Upstream_errors_are_failures_never_an_allow()
    {
        var approved = await Approved(Slf4j, "2.0.9");
        var upstream = RecordedUpstream.Maven()
            .Status("/maven2/org/slf4j/slf4j-api/maven-metadata.xml", HttpStatusCode.InternalServerError)
            .Throws("/maven2/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar");
        var provider = Provider(upstream);

        var metadata = await Assert.ThrowsAsync<UpstreamException>(() => provider.GetMetadataAsync(new MetadataRequest(Slf4j), [approved], Gate, CancellationToken.None));
        var download = await Assert.ThrowsAsync<UpstreamException>(() => provider.OpenApprovedArtifactAsync(new ArtifactRequest(Slf4j, "2.0.9", "slf4j-api-2.0.9.jar"), approved, CancellationToken.None));

        Assert.Equal(UpstreamFailure.Unavailable, metadata.Failure);
        Assert.Equal(UpstreamFailure.Unavailable, download.Failure);
    }

    [Fact]
    public async Task A_throttled_repository_is_asked_again()
    {
        var calls = 0;
        var upstream = RecordedUpstream.Maven();
        var metadata = File.ReadAllBytes(RecordedUpstream.Fixture("maven", "org", "slf4j", "slf4j-api", "maven-metadata.xml"));
        upstream.Route("/maven2/org/slf4j/slf4j-api/maven-metadata.xml", () => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(10)) } }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(metadata) });

        var facts = await Describe(Provider(upstream), Slf4j, "2.0.9");

        Assert.Equal(2, calls);
        Assert.Equal("2.0.8", facts.PreviousVersion);
    }

    [Fact]
    public async Task A_maven_plugin_is_flagged_as_running_inside_the_build()
    {
        var pom = """<project xmlns="http://maven.apache.org/POM/4.0.0"><modelVersion>4.0.0</modelVersion><groupId>org.example</groupId><artifactId>demo-maven-plugin</artifactId><version>1.0</version><packaging>maven-plugin</packaging></project>""";
        var upstream = new RecordedUpstream()
            .Bytes("/maven2/org/example/demo-maven-plugin/1.0/demo-maven-plugin-1.0.pom", Encoding.UTF8.GetBytes(pom))
            .Bytes("/maven2/org/example/demo-maven-plugin/1.0/demo-maven-plugin-1.0.jar", [0x50, 0x4b]);

        var facts = await Describe(Provider(upstream), "org.example/demo-maven-plugin", "1.0");

        Assert.Equal([MavenProvider.BuildPlugin], facts.InstallScripts);
        Assert.Equal(2, facts.Files!.Files.Count);
    }

    [Fact]
    public async Task A_versions_jar_opens_for_comparing_at_the_hash_flock_computed_and_a_pom_only_version_has_nothing()
    {
        var archive = (await Provider(RecordedUpstream.Maven()).OpenArchiveAsync(Jspecify, "1.0.0", null, CancellationToken.None))!;
        await using var artifact = archive.Artifact;
        using var bytes = new MemoryStream();
        await artifact.Content.CopyToAsync(bytes);
        var pomOnly = await Assert.ThrowsAsync<UpstreamException>(() => Provider(RecordedUpstream.Maven()).OpenArchiveAsync("org.slf4j/slf4j-parent", "2.0.9", null, CancellationToken.None));

        Assert.Equal("jspecify-1.0.0.jar", archive.FileName);
        Assert.Equal(ArchiveFormat.Zip, archive.Format);
        Assert.True(archive.Expected.Matches(System.Security.Cryptography.SHA256.HashData(bytes.ToArray())));
        Assert.Equal(UpstreamFailure.NotFound, pomOnly.Failure);
    }
}
