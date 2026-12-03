using System.Net;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Integration;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Advisories.Tests;

/// <summary>Sprint 8: container images are scanned with Trivy, and a scan that can't finish fails closed.</summary>
public sealed class TrivyScannerTests
{
    private const string Image = "docker.io/library/hello-world";
    private static readonly AdvisoryQuery HelloWorld = new(Image, RecordedUpstream.HelloWorldIndex);

    private sealed class FakeTrivy(int exitCode, string output, string error = "") : ITrivyRunner
    {
        public List<IReadOnlyList<string>> Runs { get; } = [];

        public Task<(int ExitCode, string Output, string Error)> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Runs.Add(arguments);
            return Task.FromResult((exitCode, output, error));
        }
    }

    private sealed class MissingTrivy : ITrivyRunner
    {
        public Task<(int ExitCode, string Output, string Error)> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            throw new System.ComponentModel.Win32Exception(2, "No such file or directory");
    }

    private static TrivyScanner Scanner(ITrivyRunner runner, AdvisoriesOptions? options = null, RecordedUpstream? reports = null)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(TrivyScanner.HttpClientName);
        services.Configure<HttpClientFactoryOptions>(TrivyScanner.HttpClientName, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = reports ?? RecordedUpstream.TrivyReports()));
        return new TrivyScanner(runner, services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>(), Options.Create(options ?? new AdvisoriesOptions()));
    }

    private static string Report => File.ReadAllText(RecordedUpstream.Fixture("oci", "trivy-report.json"));

    [Fact]
    public async Task Trivy_scans_the_image_upstream_by_digest_keeping_nothing_on_disk()
    {
        var trivy = new FakeTrivy(0, Report);

        await Scanner(trivy).QueryAsync([HelloWorld], CancellationToken.None);

        var arguments = Assert.Single(trivy.Runs);
        Assert.Equal("image", arguments[0]);
        Assert.Equal($"{Image}@{RecordedUpstream.HelloWorldIndex}", arguments[^1]);
        Assert.Contains("--scanners", arguments);
        Assert.Equal("memory", arguments[arguments.ToList().IndexOf("--cache-backend") + 1]);
        Assert.Equal("remote", arguments[arguments.ToList().IndexOf("--image-src") + 1]);
        Assert.DoesNotContain("--server", arguments);
    }

    [Fact]
    public async Task A_trivy_server_does_the_scanning_when_one_is_set()
    {
        var trivy = new FakeTrivy(0, Report);
        var options = new AdvisoriesOptions();
        options.Trivy.Server = new Uri("http://trivy:4954");

        await Scanner(trivy, options).QueryAsync([HelloWorld], CancellationToken.None);

        var arguments = trivy.Runs.Single().ToList();
        // No trailing slash: Trivy appends "/twirp/...", and the server redirects "//twirp" (307), which the client can't follow.
        Assert.Equal("http://trivy:4954", arguments[arguments.IndexOf("--server") + 1]);
    }

    [Fact]
    public async Task Findings_are_one_advisory_per_vulnerability_naming_every_package_it_affects()
    {
        var found = (await Scanner(new FakeTrivy(0, Report)).QueryAsync([HelloWorld], CancellationToken.None))[HelloWorld];

        Assert.Equal(["CVE-2099-1000", "CVE-2099-1001"], found.Select(v => v.Id));
        var openssl = found[0];
        Assert.Equal(AdvisorySeverity.High, openssl.Severity);
        Assert.Equal("openssl: made-up remote code execution in TLS handshakes", openssl.Summary);
        Assert.Equal(["ALPINE-2099-1000"], openssl.Aliases);
        Assert.Equal(["CVE-2099-1000"], openssl.Cves);
        Assert.Equal(["3.3.2-r0"], openssl.FixedIn);
        Assert.Equal("https://avd.aquasec.com/nvd/cve-2099-1000", openssl.Url);
        Assert.Equal(["libcrypto3", "libssl3"], openssl.Components.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.All(openssl.Components, c => Assert.Equal("alpine", c.Type));

        var busybox = found[1];
        Assert.Equal(AdvisorySeverity.Moderate, busybox.Severity);
        Assert.Equal("busybox: a made-up out-of-bounds read in awk", busybox.Summary);
        Assert.Empty(busybox.FixedIn);
        Assert.Null(Assert.Single(busybox.Components).FixedVersion);
    }

    [Fact]
    public async Task A_clean_image_has_no_advisories()
    {
        var found = await Scanner(new FakeTrivy(0, "{\"SchemaVersion\":2,\"Results\":[{\"Target\":\"x\",\"Class\":\"os-pkgs\",\"Type\":\"debian\"}]}"))
            .QueryAsync([HelloWorld], CancellationToken.None);

        Assert.Empty(found[HelloWorld]);
    }

    [Theory]
    [InlineData(1, "", "FATAL\tunable to find the specified image")]
    [InlineData(0, "not json", "")]
    [InlineData(0, "{\"SchemaVersion\":1}", "")]
    public async Task A_scan_that_fails_or_cant_be_read_fails_closed(int exitCode, string output, string error)
    {
        var ex = await Assert.ThrowsAsync<AdvisorySourceException>(() => Scanner(new FakeTrivy(exitCode, output, error)).QueryAsync([HelloWorld], CancellationToken.None));

        Assert.Contains(Image, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_trivy_images_can_not_be_scanned_and_say_why()
    {
        var ex = await Assert.ThrowsAsync<AdvisorySourceException>(() => Scanner(new MissingTrivy()).QueryAsync([HelloWorld], CancellationToken.None));

        Assert.Contains("Advisories:Trivy", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_image_named_by_tag_is_never_scanned()
    {
        var trivy = new FakeTrivy(0, Report);

        await Assert.ThrowsAsync<AdvisorySourceException>(() => Scanner(trivy).QueryAsync([new AdvisoryQuery(Image, "latest")], CancellationToken.None));
        Assert.Empty(trivy.Runs);
    }

    [Fact]
    public async Task Reports_can_come_from_a_report_server_instead()
    {
        var reports = RecordedUpstream.TrivyReports().Report($"{Image}@{RecordedUpstream.HelloWorldIndex}", RecordedUpstream.Fixture("oci", "trivy-report.json"));
        var options = new AdvisoriesOptions();
        options.Trivy.ReportServer = new Uri(RecordedUpstream.TrivyServer);
        var trivy = new FakeTrivy(1, string.Empty);

        var found = await Scanner(trivy, options, reports).QueryAsync([HelloWorld], CancellationToken.None);

        Assert.Equal(2, found[HelloWorld].Count);
        Assert.Empty(trivy.Runs);
    }

    [Fact]
    public async Task A_report_server_that_fails_fails_closed()
    {
        var reports = RecordedUpstream.TrivyReports().Status($"/{Image}@{RecordedUpstream.HelloWorldIndex}", HttpStatusCode.BadGateway);
        var options = new AdvisoriesOptions();
        options.Trivy.ReportServer = new Uri(RecordedUpstream.TrivyServer);

        await Assert.ThrowsAsync<AdvisorySourceException>(() => Scanner(new FakeTrivy(0, Report), options, reports).QueryAsync([HelloWorld], CancellationToken.None));
    }
}
