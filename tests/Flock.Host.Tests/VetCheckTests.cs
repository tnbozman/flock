using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 4's demo, kept as a regression test: a clean tree goes green and auto-approves. A tree
/// with a KEV-listed CVE is red and waits, and a recorded assessment releases it. A scan of the
/// flock quarantines at once, and the gate fails closed when the advisory feeds can't answer.
/// </summary>
public sealed class VetCheckTests : IAsyncLifetime
{
    private const string LeftPad120 = "sha512-OQadpCyFCT/VLniZQgym8d3/ofIJtuZyw2ibsVeIUOexKgW/osn8+mMFJbwGMPeDC4GnLzD8q115WPCDx4YRWg==";
    private const string LeftPad113 = "sha512-m3z9QHpSXmd2H8Z5jnSXbGONPty4dFQfH1QpGgivzrEzICgsi50j9S+aGc77EaLoHpbw0BzP5+k1pp2UajTRuw==";

    private readonly FlockHostFactory _host = new();

    public Task InitializeAsync()
    {
        _ = _host.Server;
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private HttpClient Lead() => _host.CreateClient(TestTokens.Keycloak("lead", "flock.reader", "flock.team-lead"));

    private HttpClient Cyber() => _host.CreateClient(TestTokens.Keycloak("cyber", "flock.reader", "flock.cyber-lead"));

    private static string LeftPad(string version, string integrity) =>
        "{\"lockfileVersion\":3,\"packages\":{\"\":{\"dependencies\":{\"left-pad\":\"" + version + "\"}}," +
        "\"node_modules/left-pad\":{\"version\":\"" + version + "\",\"resolved\":\"https://registry.npmjs.org/left-pad/-/left-pad-" + version + ".tgz\"," +
        "\"integrity\":\"" + integrity + "\"}}}";


    private static object Request(string lockfile) =>
        new { ecosystem = "npm", project = "billing-web", justification = "Padding invoice numbers", lockfile };

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private static Uri Path(string path) => new(path, UriKind.Relative);

    [Fact]
    public async Task A_clean_tree_goes_green_and_auto_approves()
    {
        await _host.RecordAsync("npm", "left-pad", "1.2.0", PackageState.Approved, LeftPad120);

        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Request(LeftPad("1.3.0", RecordedUpstream.LeftPad130Integrity))), HttpStatusCode.Created);

        var item = submitted.GetProperty("items")[0];
        Assert.Equal("Green", item.GetProperty("evidence").GetProperty("tier").GetString());
        Assert.Equal("SameLineage", item.GetProperty("evidence").GetProperty("lane").GetString());
        Assert.Equal("Approved", submitted.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal("flock policy (green tier)", submitted.GetProperty("decidedByName").GetString());

        // The gate serves it, verified against the hash recorded at approval.
        var tarball = await Dev().GetAsync(Path("/npm/left-pad/-/left-pad-1.3.0.tgz"));
        Assert.Equal(HttpStatusCode.OK, tarball.StatusCode);
        Assert.Equal(RecordedUpstream.LeftPad130Integrity, RecordedUpstream.Sha512(await tarball.Content.ReadAsByteArrayAsync()));
    }

    [Fact]
    public async Task A_tree_with_a_known_exploited_cve_is_red_and_waits_until_a_cyber_lead_assesses_it()
    {
        await _host.RecordAsync("npm", "left-pad", "1.2.0", PackageState.Approved, LeftPad120);

        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Request(LeftPad("1.1.3", LeftPad113))), HttpStatusCode.Created);
        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();
        Assert.Equal("Pending", submitted.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal("Red", submitted.GetProperty("summary").GetProperty("tier").GetString());
        Assert.Equal(1, submitted.GetProperty("summary").GetProperty("needsAssessmentCount").GetInt32());
        var advisory = submitted.GetProperty("items")[0].GetProperty("evidence").GetProperty("advisories")[0];
        Assert.Equal("GHSA-f1ck-kev0-0001", advisory.GetProperty("id").GetString());
        Assert.True(advisory.GetProperty("knownExploited").GetBoolean());

        // A team lead can't wave it through, and a developer can't assess it.
        var approve = await Json(await Lead().PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "Looks fine" }), HttpStatusCode.Conflict);
        Assert.EndsWith("#review.needs-assessment", approve.GetProperty("type").GetString(), StringComparison.Ordinal);
        var assessment = new { purl = "pkg:npm/left-pad@1.1.3", rationale = "We never pass untrusted input to leftPad; not reachable.", days = 30 };
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().PostAsJsonAsync(Path("/api/v1/assessments"), assessment)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Lead().PostAsJsonAsync(Path("/api/v1/assessments"), assessment)).StatusCode);

        // A cyber lead records an assessment, and that releases the tree: nothing else is in doubt.
        var recorded = await Json(await Cyber().PostAsJsonAsync(Path("/api/v1/assessments"), assessment), HttpStatusCode.Created);
        Assert.Equal("Keycloak cyber", recorded.GetProperty("assessedBy").GetString());

        var after = await Json(await Dev().GetAsync(Path($"/api/v1/requests/{id}")), HttpStatusCode.OK);
        Assert.Equal("Approved", after.GetProperty("summary").GetProperty("status").GetString());
        var status = await Json(await Dev().GetAsync(Path("/api/v1/status?purl=pkg:npm/left-pad@1.1.3")), HttpStatusCode.OK);
        Assert.Equal("Approved", status.GetProperty("state").GetString());
        Assert.True(status.GetProperty("riskAcceptedUntil").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddDays(29));
    }

    [Fact]
    public async Task A_scan_quarantines_a_severe_version_in_the_flock_at_once()
    {
        await _host.RecordAsync("npm", "left-pad", "1.1.3", PackageState.Approved, LeftPad113);
        await _host.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);

        Assert.Equal(HttpStatusCode.Forbidden, (await Lead().PostAsync(Path("/api/v1/advisories/scan"), null)).StatusCode);
        var scan = await Json(await Cyber().PostAsync(Path("/api/v1/advisories/scan"), null), HttpStatusCode.OK);

        Assert.Equal(2, scan.GetProperty("checked").GetInt32());
        Assert.Equal(1, scan.GetProperty("quarantined").GetInt32());
        var denied = await Json(await Dev().GetAsync(Path("/npm/left-pad/-/left-pad-1.1.3.tgz")), HttpStatusCode.Forbidden);
        Assert.Contains("GHSA-f1ck-kev0-0001", denied.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await Dev().GetAsync(Path("/npm/left-pad/-/left-pad-1.3.0.tgz"))).StatusCode);
    }

    [Fact]
    public async Task When_the_advisory_feeds_cant_answer_nothing_is_approved()
    {
        _host.Feeds.Respond("/v1/querybatch", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        var response = await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Request(LeftPad("1.3.0", RecordedUpstream.LeftPad130Integrity)));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Dev().GetAsync(Path("/npm/left-pad"))).StatusCode);
    }
}
