using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Advisories.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 6's demo, kept as a regression test: a new CVE quarantines a version within the hour and
/// notifies whoever asked for it. A yanked version is flagged as a lost sheep and leaves the flock.
/// </summary>
public sealed class WatchAndHeadCountTests : IAsyncLifetime
{
    private const string LeftPad120 = "sha512-OQadpCyFCT/VLniZQgym8d3/ofIJtuZyw2ibsVeIUOexKgW/osn8+mMFJbwGMPeDC4GnLzD8q115WPCDx4YRWg==";
    private const string LeftPad113 = "sha512-m3z9QHpSXmd2H8Z5jnSXbGONPty4dFQfH1QpGgivzrEzICgsi50j9S+aGc77EaLoHpbw0BzP5+k1pp2UajTRuw==";

    private readonly FlockHostFactory _host = new();
    private bool _advisoryPublished;

    public Task InitializeAsync()
    {
        // OSV knows nothing until the test publishes the advisory; then it answers from fixtures/osv.
        var osv = new HttpMessageInvoker(RecordedUpstream.Advisories());
        _host.Feeds.Respond("/v1/querybatch", async request =>
        {
            if (_advisoryPublished)
            {
                return await osv.SendAsync(request, CancellationToken.None);
            }

            var queries = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!["queries"]!.AsArray();
            var empty = new JsonObject { ["results"] = new JsonArray([.. queries.Select(_ => (JsonNode)new JsonObject())]) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(empty.ToJsonString(), Encoding.UTF8, "application/json") };
        });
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

    private HttpClient Admin() => _host.CreateClient(TestTokens.Keycloak("admin", "flock.reader", "flock.admin"));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonElement.Parse(body);
    }

    private static async Task<List<string>> Titles(HttpClient client) =>
        [.. (await Json(await client.GetAsync(Path("/api/v1/notifications")), HttpStatusCode.OK)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()!)];

    [Fact]
    public async Task A_new_cve_quarantines_a_version_within_the_hour_and_tells_whoever_asked_for_it()
    {
        await _host.RecordAsync("npm", "left-pad", "1.2.0", PackageState.Approved, LeftPad120);
        var lockfile = "{\"lockfileVersion\":3,\"packages\":{\"\":{\"dependencies\":{\"left-pad\":\"1.1.3\"}}," +
            "\"node_modules/left-pad\":{\"version\":\"1.1.3\",\"resolved\":\"https://registry.npmjs.org/left-pad/-/left-pad-1.1.3.tgz\",\"integrity\":\"" + LeftPad113 + "\"}}}";

        // Clean today, so it's green and joins on its own.
        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), new { ecosystem = "npm", project = "billing-web", justification = "Padding invoice numbers", lockfile }), HttpStatusCode.Created);
        Assert.Equal("Approved", submitted.GetProperty("summary").GetProperty("status").GetString());
        Assert.Contains("1.1.3", await (await Dev().GetAsync(Path("/npm/left-pad"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // A known-exploited CVE is published. The watch's next round (it runs every hour) quarantines it.
        _advisoryPublished = true;
        await _host.Services.GetRequiredService<IFlockWatch>().RunAsync(CancellationToken.None);

        var status = await Json(await Dev().GetAsync(Path("/api/v1/status?purl=pkg:npm/left-pad@1.1.3")), HttpStatusCode.OK);
        Assert.Equal("Quarantined", status.GetProperty("state").GetString());
        Assert.Contains("flock watch (hourly)", status.GetProperty("decision").GetProperty("by").GetString(), StringComparison.Ordinal);
        var denied = await Json(await Dev().GetAsync(Path("/npm/left-pad/-/left-pad-1.1.3.tgz")), HttpStatusCode.Forbidden);
        Assert.Contains("GHSA-f1ck-kev0-0001", denied.GetProperty("detail").GetString(), StringComparison.Ordinal);
        var watch = await Json(await Dev().GetAsync(Path("/api/v1/advisories/watch")), HttpStatusCode.OK);
        Assert.Equal(1, watch.GetProperty("lastResult").GetProperty("quarantined").GetInt32());

        // Whoever asked for it hears, and so do the cyber leads. Others don't.
        Assert.Contains("left-pad@1.1.3 is quarantined", await Titles(Dev()));
        Assert.Contains("left-pad@1.1.3 is quarantined", await Titles(Cyber()));
        Assert.DoesNotContain("left-pad@1.1.3 is quarantined", await Titles(Lead()));

        var inbox = await Json(await Dev().GetAsync(Path("/api/v1/notifications")), HttpStatusCode.OK);
        Assert.Equal(3, inbox.GetProperty("unread").GetInt32()); // approved by policy, quarantined, then a fix (1.2.0) is in the flock
        Assert.Contains(await Titles(Dev()), t => t.Contains("1.2.0", StringComparison.Ordinal));
        await Json(await Dev().PostAsJsonAsync(Path("/api/v1/notifications/read"), new { all = true }), HttpStatusCode.OK);
        Assert.Equal(0, (await Json(await Dev().GetAsync(Path("/api/v1/notifications")), HttpStatusCode.OK)).GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task A_yanked_version_is_flagged_as_a_lost_sheep_and_leaves_the_flock()
    {
        var requirements = File.ReadAllText(RecordedUpstream.Fixture("pypi", "requirements.txt"))
            .Replace("python-dateutil==2.9.0.post0 ; python_version >= \"3.8\"\n", string.Empty, StringComparison.Ordinal);
        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), new { ecosystem = "pypi", project = "billing-api", justification = "HTTP calls to the payment provider", lockfile = requirements }), HttpStatusCode.Created);
        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();
        Assert.Equal("Pending", submitted.GetProperty("summary").GetProperty("status").GetString());
        await Json(await Lead().PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "Widely used, maintained" }), HttpStatusCode.OK);
        Assert.Contains("billing-api is approved", await Titles(Dev()));
        Assert.Contains("requests-2.32.3-py3-none-any.whl", await (await Dev().GetAsync(Path("/pypi/simple/requests/"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Upstream yanks requests 2.32.3.
        _host.PyPI.Route("/simple/requests/", () =>
        {
            var page = JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("pypi", "requests.json")))!.AsObject();
            foreach (var file in page["files"]!.AsArray().Where(f => f!["filename"]!.GetValue<string>().StartsWith("requests-2.32.3", StringComparison.Ordinal)))
            {
                file!["yanked"] = "Broke proxies";
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page.ToJsonString(), Encoding.UTF8, "application/vnd.pypi.simple.v1+json") };
        });

        // Only cyber leads and admins count the flock by hand; the nightly head count needs nobody.
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().PostAsync(Path("/api/v1/head-count"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Lead().PostAsync(Path("/api/v1/head-count"), null)).StatusCode);
        var count = await Json(await Admin().PostAsync(Path("/api/v1/head-count"), null), HttpStatusCode.OK);

        Assert.Equal(2, count.GetProperty("checked").GetInt32());
        Assert.Equal(["pkg:pypi/requests@2.32.3"], count.GetProperty("lost").EnumerateArray().Select(l => l.GetString()));
        var status = await Json(await Dev().GetAsync(Path("/api/v1/status?purl=pkg:pypi/requests@2.32.3")), HttpStatusCode.OK);
        Assert.Equal("MissingUpstream", status.GetProperty("state").GetString());
        Assert.Contains("a head count by Keycloak admin", status.GetProperty("reason").GetString(), StringComparison.Ordinal);
        var denied = await Json(await Dev().GetAsync(Path("/pypi/files/requests/2.32.3/requests-2.32.3-py3-none-any.whl")), HttpStatusCode.Forbidden);
        Assert.Contains("gone upstream", denied.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await Dev().GetAsync(Path("/pypi/simple/six/"))).StatusCode);

        Assert.Contains("requests@2.32.3 is a lost sheep", await Titles(Dev()));
        Assert.Contains("requests@2.32.3 is a lost sheep", await Titles(Lead()));
        var last = await Json(await Dev().GetAsync(Path("/api/v1/head-count")), HttpStatusCode.OK);
        Assert.Equal("Keycloak admin", last.GetProperty("by").GetString());
    }
}
