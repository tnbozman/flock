using Flock.Providers.Sdk;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Flock.Providers.Npm.Tests;

/// <summary>What the npm provider tells the vet check about a version, from recorded registry answers.</summary>
public sealed class NpmVersionFactsTests
{
    private static IEcosystemProvider Provider(RecordedUpstream upstream)
    {
        var services = new ServiceCollection().AddNpmProvider(new ConfigurationBuilder().Build());
        services.Configure<HttpClientFactoryOptions>(NpmProvider.HttpClientName, o =>
            o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = upstream));
        return services.BuildServiceProvider().GetRequiredService<IEcosystemProvider>();
    }

    private static async Task<VersionFacts> Describe(string name, string version) =>
        (await Provider(RecordedUpstream.Npm()).DescribeVersionsAsync(name, [version], CancellationToken.None))[version]!;

    [Fact]
    public async Task A_plain_version_has_its_hash_publisher_and_nothing_to_flag()
    {
        var facts = await Describe("left-pad", "1.3.0");

        Assert.Equal(RecordedUpstream.LeftPad130Integrity, facts.Integrity.ToString());
        Assert.Equal("stevemao", facts.Publisher);
        Assert.Equal("1.2.0", facts.PreviousVersion);
        Assert.Equal("stevemao", facts.PreviousPublisher);
        Assert.False(facts.PublisherChanged);
        Assert.Empty(facts.InstallScripts);
        Assert.False(facts.HasProvenance);
        Assert.Equal(new DateTimeOffset(2018, 4, 9, 1, 10, 45, 796, TimeSpan.Zero), facts.PublishedAt);
        Assert.Null(facts.ResemblesPopular);
    }

    [Fact]
    public async Task A_new_publisher_is_noticed_against_the_previous_version()
    {
        var facts = await Describe("left-pad", "1.1.0");

        Assert.Equal(("1.0.2", "westlac", "stevemao"), (facts.PreviousVersion, facts.PreviousPublisher, facts.Publisher));
        Assert.True(facts.PublisherChanged);
    }

    [Fact]
    public async Task Install_scripts_and_provenance_are_reported()
    {
        var before = await Describe("esbuild", "0.25.12");
        var after = await Describe("esbuild", "0.26.0");

        Assert.Equal(["postinstall: node install.js"], before.InstallScripts);
        Assert.False(before.HasProvenance);
        Assert.True(after.HasProvenance);
        Assert.Equal(("evanw", "GitHub Actions"), (after.PreviousPublisher, after.Publisher));
    }

    [Fact]
    public async Task The_first_version_has_no_previous_one()
    {
        var facts = await Describe("left-pad", "0.0.0");

        Assert.Null(facts.PreviousVersion);
        Assert.False(facts.PublisherChanged);
    }

    [Fact]
    public async Task A_version_upstream_doesnt_have_is_null()
    {
        var facts = await Provider(RecordedUpstream.Npm()).DescribeVersionsAsync("left-pad", ["9.9.9"], CancellationToken.None);

        Assert.Null(facts["9.9.9"]);
    }

    [Fact]
    public async Task Upstream_failure_is_never_an_answer()
    {
        var upstream = RecordedUpstream.Npm().Throws("/left-pad");

        var failure = await Assert.ThrowsAsync<UpstreamException>(() =>
            Provider(upstream).DescribeVersionsAsync("left-pad", ["1.3.0"], CancellationToken.None));
        Assert.Equal(UpstreamFailure.Unavailable, failure.Failure);
    }

    [Theory]
    [InlineData("lodahs", "lodash")]
    [InlineData("expresss", "express")]
    [InlineData("reactt", "react")]
    [InlineData("@typess/node", "@types/node")]
    [InlineData("crossenv", "cross-env")]
    public void Names_one_slip_from_a_popular_package_are_flagged(string name, string popular) =>
        Assert.Equal(popular, NpmPopularPackages.Resembles(name));

    [Theory]
    [InlineData("lodash")]
    [InlineData("left-pad")]
    [InlineData("esbuild")]
    [InlineData("vue")]
    [InlineData("a")]
    public void Popular_and_unrelated_names_are_not_flagged(string name) =>
        Assert.Null(NpmPopularPackages.Resembles(name));
}
