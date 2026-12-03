using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>The gate and a recorded npm registry, with left-pad 1.3.0 approved.</summary>
public sealed class NpmGatewayFixture : IAsyncLifetime
{
    public FlockHostFactory Host { get; } = new();

    public static readonly byte[] Tarball = File.ReadAllBytes(RecordedUpstream.Fixture("npm", "left-pad-1.3.0.tgz"));

    public async Task InitializeAsync()
    {
        _ = Host.Server;
        await Host.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
        await Host.RecordAsync("npm", "left-pad", "1.1.3", PackageState.Quarantined, "sha512-x", "GHSA-test affects this version.");

        // Approved, but the bytes upstream will be swapped for something else.
        await Host.RecordAsync("npm", "tampered", "1.0.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
        Host.Upstream.Bytes("/tampered/-/tampered-1.0.0.tgz", Encoding.UTF8.GetBytes("not what was approved"));

        // Approved, but large enough that part is sent before the hash is known.
        var large = new byte[512 * 1024];
        Random.Shared.NextBytes(large);
        await Host.RecordAsync("npm", "large-tampered", "1.0.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
        Host.Upstream.Bytes("/large-tampered/-/large-tampered-1.0.0.tgz", large);

        // Approved and listed by flock, but deleted upstream: a lost sheep.
        await Host.RecordAsync("npm", "lost-sheep", "1.0.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);

        // Approved, and the upstream registry is down.
        await Host.RecordAsync("npm", "flaky", "1.0.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
        Host.Upstream.Status("/flaky", HttpStatusCode.ServiceUnavailable).Throws("/flaky/-/flaky-1.0.0.tgz");
    }

    public Task DisposeAsync()
    {
        Host.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Sprint 2's demo, kept as a regression test: the npm provider's contract through the real host.
/// An approved version is visible and downloads with a verified hash; an unapproved version is
/// absent from metadata and a direct download is denied with a reason; upstream errors are 502.
/// </summary>
public sealed class GatewayTests(NpmGatewayFixture fixture) : IClassFixture<NpmGatewayFixture>
{
    private HttpClient Developer() => fixture.Host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.requester"));

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("error").GetString()));
        return problem;
    }

    [Fact]
    public async Task The_gate_needs_a_signed_in_reader()
    {
        var anonymous = await fixture.Host.CreateClient().GetAsync(new Uri("/npm/left-pad", UriKind.Relative));
        var newcomer = await fixture.Host.CreateClient(TestTokens.Keycloak("newcomer")).GetAsync(new Uri("/npm/left-pad", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, newcomer.StatusCode);
    }

    [Fact]
    public async Task Metadata_shows_only_approved_versions_with_tarballs_through_the_gate()
    {
        var response = await Developer().GetAsync(new Uri("/npm/left-pad", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var doc = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(["1.3.0"], doc["versions"]!.AsObject().Select(v => v.Key));
        Assert.Equal("1.3.0", doc["dist-tags"]!["latest"]!.GetValue<string>());
        Assert.Equal("http://localhost/npm/left-pad/-/left-pad-1.3.0.tgz", doc["versions"]!["1.3.0"]!["dist"]!["tarball"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_approved_tarball_downloads_with_its_approved_hash()
    {
        var response = await Developer().GetAsync(new Uri("/npm/left-pad/-/left-pad-1.3.0.tgz", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(RecordedUpstream.LeftPad130Integrity, RecordedUpstream.Sha512(bytes));
        Assert.Equal(NpmGatewayFixture.Tarball.Length, response.Content.Headers.ContentLength);
    }

    [Fact]
    public async Task An_unapproved_version_is_denied_with_a_reason_without_asking_upstream()
    {
        var response = await Developer().GetAsync(new Uri("/npm/left-pad/-/left-pad-1.2.0.tgz", UriKind.Relative));

        var problem = await Problem(response, HttpStatusCode.Forbidden, "gateway.not-approved");
        Assert.Contains("isn't in the flock", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("/left-pad/-/left-pad-1.2.0.tgz", fixture.Host.Upstream.Requests);
    }

    [Fact]
    public async Task A_quarantined_version_is_denied_with_the_advisory()
    {
        var response = await Developer().GetAsync(new Uri("/npm/left-pad/-/left-pad-1.1.3.tgz", UriKind.Relative));

        var problem = await Problem(response, HttpStatusCode.Forbidden, "gateway.not-approved");
        var detail = problem.GetProperty("detail").GetString()!;
        Assert.Contains("quarantine", detail, StringComparison.Ordinal);
        Assert.Contains("GHSA-test", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_package_with_nothing_approved_is_not_in_the_flock_and_upstream_is_never_asked()
    {
        var response = await Developer().GetAsync(new Uri("/npm/@types%2fnode", UriKind.Relative));

        await Problem(response, HttpStatusCode.NotFound, "gateway.not-in-flock");
        Assert.DoesNotContain("/@types%2fnode", fixture.Host.Upstream.Requests);
    }

    [Fact]
    public async Task Bytes_that_do_not_match_the_approved_hash_are_never_served()
    {
        var response = await Developer().GetAsync(new Uri("/npm/tampered/-/tampered-1.0.0.tgz", UriKind.Relative));

        await Problem(response, HttpStatusCode.BadGateway, "gateway.integrity-mismatch");
    }

    [Fact]
    public async Task A_large_mismatched_download_is_cut_off_before_it_completes()
    {
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            var response = await Developer().GetAsync(new Uri("/npm/large-tampered/-/large-tampered-1.0.0.tgz", UriKind.Relative));
            await response.Content.ReadAsByteArrayAsync();
        });
    }

    [Fact]
    public async Task An_approved_version_deleted_upstream_is_a_lost_sheep_not_a_cache_hit()
    {
        var response = await Developer().GetAsync(new Uri("/npm/lost-sheep/-/lost-sheep-1.0.0.tgz", UriKind.Relative));

        await Problem(response, HttpStatusCode.NotFound, "gateway.missing-upstream");
    }

    [Theory]
    [InlineData("/npm/flaky")]
    [InlineData("/npm/flaky/-/flaky-1.0.0.tgz")]
    public async Task Upstream_failures_are_502_never_an_allow(string path)
    {
        var response = await Developer().GetAsync(new Uri(path, UriKind.Relative));

        await Problem(response, HttpStatusCode.BadGateway, "gateway.upstream-unavailable");
    }

    [Theory]
    [InlineData("/npm/-/v1/search?text=left-pad")]
    [InlineData("/npm/left-pad/-/right-pad-1.0.0.tgz")]
    public async Task Requests_the_gate_does_not_serve_are_404(string path)
    {
        var response = await Developer().GetAsync(new Uri(path, UriKind.Relative));

        await Problem(response, HttpStatusCode.NotFound, "gateway.unsupported");
    }
}
