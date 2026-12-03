using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;

namespace Flock.Providers.NuGet.Tests;

public sealed class NuGetRequestParserTests
{
    [Theory]
    [InlineData("v3-flatcontainer/Newtonsoft.Json/index.json", "newtonsoft.json")]
    [InlineData("v3-flatcontainer/microsoft.bcl.hashcode/index.json", "microsoft.bcl.hashcode")]
    public void A_version_list_is_metadata_for_the_lower_case_id(string path, string id)
    {
        Assert.Equal(new MetadataRequest(id), NuGetRequestParser.Parse(path));
    }

    [Fact]
    public void A_package_download_names_its_id_and_version()
    {
        Assert.Equal(
            new ArtifactRequest("newtonsoft.json", "13.0.3", "newtonsoft.json.13.0.3.nupkg"),
            NuGetRequestParser.Parse("v3-flatcontainer/newtonsoft.json/13.0.3/newtonsoft.json.13.0.3.nupkg"));
    }

    [Theory]
    [InlineData("v3-flatcontainer/newtonsoft.json/13.0.3/other.13.0.3.nupkg")]
    [InlineData("v3-flatcontainer/newtonsoft.json/13.0.3/newtonsoft.json.nuspec")]
    [InlineData("v3-flatcontainer/../secrets/index.json")]
    [InlineData("v3-flatcontainer/bad id/index.json")]
    [InlineData("query?q=json")]
    [InlineData("api/v2/package")]
    [InlineData("")]
    public void Anything_else_is_unsupported(string path)
    {
        Assert.IsType<UnsupportedRequest>(NuGetRequestParser.Parse(path));
    }

    [Theory]
    [InlineData("13.0.3", "13.0.3")]
    [InlineData("1.0", "1.0.0")]
    [InlineData("1.0.0.0", "1.0.0")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData("1.0.0-Beta.1", "1.0.0-beta.1")]
    [InlineData("1.0.0+build.5", "1.0.0")]
    [InlineData("01.002.3", "1.2.3")]
    public void Versions_are_normalised_as_nuget_does(string version, string normalised)
    {
        Assert.Equal(normalised, NuGetVersion.Normalize(version));
    }

    [Theory]
    [InlineData("1.0.0-beta", "1.0.0")]
    [InlineData("1.0.0", "1.0.1")]
    [InlineData("1.0.0-alpha", "1.0.0-beta")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.10")]
    [InlineData("10.0.3", "13.0.3")]
    public void Versions_order_by_semantic_versioning(string lower, string higher)
    {
        Assert.True(NuGetVersion.Compare(lower, higher) < 0);
        Assert.True(NuGetVersion.Compare(higher, lower) > 0);
    }

    [Theory]
    [InlineData("newtonsoft.jsn", "newtonsoft.json")]
    [InlineData("newtonsoft-json", "newtonsoft.json")]
    [InlineData("serilog.sinks.consol", "serilog.sinks.console")]
    public void Names_a_slip_away_from_popular_packages_are_flagged(string name, string popular)
    {
        Assert.Equal(popular, NuGetPopularPackages.Resembles(name));
    }

    [Theory]
    [InlineData("newtonsoft.json")]
    [InlineData("contoso.billing")]
    public void Popular_and_unrelated_names_are_not_flagged(string name)
    {
        Assert.Null(NuGetPopularPackages.Resembles(name));
    }
}

public sealed class PackagesLockReaderTests
{
    private static Lockfile Read() => PackagesLockReader.Read(File.ReadAllText(RecordedUpstream.Fixture("nuget", "packages.lock.json")));

    [Fact]
    public void Every_registry_package_of_every_target_framework_is_read_once()
    {
        var lockfile = Read();

        Assert.Equal(
            ["fluentassertions.json@6.1.0", "fluentassertions@6.0.0", "microsoft.bcl.hashcode@6.0.0", "microsoft.netcore.platforms@1.1.0", "netstandard.library@1.6.1",
             "newtonsoft.json@10.0.3", "newtonsoft.json@13.0.3", "system.configuration.configurationmanager@4.4.0", "system.security.cryptography.protecteddata@4.4.0"],
            lockfile.Packages.Select(p => $"{p.Name}@{p.Version}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Direct_and_transitive_dependencies_are_told_apart()
    {
        var lockfile = Read();

        Assert.True(lockfile.Packages.Single(p => p.Name == "microsoft.bcl.hashcode").Direct);
        Assert.False(lockfile.Packages.Single(p => p.Name == "fluentassertions").Direct);
        Assert.False(lockfile.Packages.Single(p => p.Version == "13.0.3").Direct);
    }

    [Fact]
    public void Lockfile_hashes_are_not_used_because_they_skip_the_signature()
    {
        Assert.All(Read().Packages, p => Assert.Null(p.Integrity));
    }

    [Fact]
    public void Project_references_are_skipped_with_a_reason()
    {
        var skipped = Assert.Single(Read().Skipped);

        Assert.Contains("Contoso.Shared", skipped, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\": 1}")]
    [InlineData("{\"version\": 3, \"dependencies\": {}}")]
    [InlineData("{\"name\": \"app\", \"lockfileVersion\": 3, \"packages\": {}}")]
    public void Anything_but_a_packages_lock_file_is_refused_with_a_next_step(string content)
    {
        var ex = Assert.Throws<InvalidLockfileException>(() => PackagesLockReader.Read(content));

        Assert.Contains("packages.lock.json", ex.Message, StringComparison.Ordinal);
    }
}
