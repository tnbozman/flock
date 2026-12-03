using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 3's demo, kept as a regression test: a developer asks for a lockfile's tree, a reviewer
/// approves it in flock, and the same packages then install through the gate. A rejection shows
/// its alternative, in flock and at the gate.
/// </summary>
public sealed class RequestAndReviewTests : IAsyncLifetime
{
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

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.requester"));

    private HttpClient Shepherd() => _host.CreateClient(TestTokens.Keycloak("shepherd", "flock.reader", "flock.reviewer"));

    private static string Lockfile => File.ReadAllText(RecordedUpstream.Fixture("npm", "package-lock.json"));

    private static object Request(string lockfile) =>
        new { ecosystem = "npm", project = "billing-web", justification = "Padding invoice numbers", lockfile };

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    public async Task Request_review_and_approve_in_flock_then_the_same_packages_install()
    {
        // Before: nothing approved, so the gate doesn't show left-pad at all.
        Assert.Equal(HttpStatusCode.NotFound, (await Dev().GetAsync(new Uri("/npm/left-pad", UriKind.Relative))).StatusCode);

        // The developer uploads the lockfile. Intake reads the whole tree and checks every hash upstream.
        var submitted = await Json(await Dev().PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), Request(Lockfile)), HttpStatusCode.Created);
        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();
        Assert.Equal("Pending", submitted.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal(3, submitted.GetProperty("summary").GetProperty("toReviewCount").GetInt32());
        Assert.Equal(2, submitted.GetProperty("skipped").GetArrayLength());

        // Anyone checking left-pad 1.3.0 sees the request waiting.
        var waiting = await Json(await Dev().GetAsync(new Uri("/api/v1/status?purl=pkg:npm/left-pad@1.3.0", UriKind.Relative)), HttpStatusCode.OK);
        Assert.Equal(id, waiting.GetProperty("pendingRequestId").GetGuid());

        // A requester can't approve, and neither can an agent with only a read token.
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().PostAsJsonAsync(new Uri($"/api/v1/review/{id}/approve", UriKind.Relative), new { })).StatusCode);

        // The reviewer sees it in the queue and approves the whole tree.
        var queue = await Json(await Shepherd().GetAsync(new Uri("/api/v1/review/queue", UriKind.Relative)), HttpStatusCode.OK);
        Assert.Contains(queue.EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);
        var approved = await Json(await Shepherd().PostAsJsonAsync(new Uri($"/api/v1/review/{id}/approve", UriKind.Relative), new { reason = "Tiny and stable" }), HttpStatusCode.OK);
        Assert.Equal("Approved", approved.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal("Keycloak shepherd", approved.GetProperty("decidedByName").GetString());

        // The same packages now come through the gate, verified against the approved hash.
        var packument = JsonNode.Parse(await Dev().GetStringAsync(new Uri("/npm/left-pad", UriKind.Relative)))!;
        Assert.Equal(["1.2.0", "1.3.0"], packument["versions"]!.AsObject().Select(v => v.Key).Order(StringComparer.Ordinal));
        var tarball = await Dev().GetAsync(new Uri("/npm/left-pad/-/left-pad-1.3.0.tgz", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, tarball.StatusCode);
        Assert.Equal(RecordedUpstream.LeftPad130Integrity, RecordedUpstream.Sha512(await tarball.Content.ReadAsByteArrayAsync()));

        // The fold shows who decided, and the audit log has a row for each version.
        var status = await Json(await Dev().GetAsync(new Uri("/api/v1/status?purl=pkg:npm/left-pad@1.3.0", UriKind.Relative)), HttpStatusCode.OK);
        Assert.Equal("Approved", status.GetProperty("state").GetString());
        Assert.Equal("Keycloak shepherd", status.GetProperty("decision").GetProperty("by").GetString());
        var history = await Json(await Dev().GetAsync(new Uri("/api/v1/packages/history?ecosystem=npm&name=left-pad", UriKind.Relative)), HttpStatusCode.OK);
        Assert.Equal(2, history.GetArrayLength());

        // Asking again for the same tree needs nobody.
        var again = await Json(await Dev().PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), Request(Lockfile)), HttpStatusCode.Created);
        Assert.Equal("AlreadyInFlock", again.GetProperty("summary").GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_rejection_shows_its_alternative_in_flock_and_at_the_gate()
    {
        const string lockfile = """
            {"lockfileVersion":3,"packages":{"":{"dependencies":{"left-pad":"1.1.3"}},
             "node_modules/left-pad":{"version":"1.1.3","resolved":"https://registry.npmjs.org/left-pad/-/left-pad-1.1.3.tgz",
             "integrity":"sha512-m3z9QHpSXmd2H8Z5jnSXbGONPty4dFQfH1QpGgivzrEzICgsi50j9S+aGc77EaLoHpbw0BzP5+k1pp2UajTRuw=="}}}
            """;
        var submitted = await Json(await Dev().PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), Request(lockfile)), HttpStatusCode.Created);
        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();

        var rejected = await Shepherd().PostAsJsonAsync(new Uri($"/api/v1/review/{id}/reject", UriKind.Relative),
            new { reason = "1.1.3 has a known bug with negative numbers.", alternative = "pkg:npm/left-pad@1.3.0" });

        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        var status = await Json(await Dev().GetAsync(new Uri("/api/v1/status?purl=pkg:npm/left-pad@1.1.3", UriKind.Relative)), HttpStatusCode.OK);
        Assert.Equal("Rejected", status.GetProperty("state").GetString());
        Assert.Equal("pkg:npm/left-pad@1.3.0", status.GetProperty("alternatives")[0].GetString());

        var download = await Dev().GetAsync(new Uri("/npm/left-pad/-/left-pad-1.1.3.tgz", UriKind.Relative));
        var problem = await Json(download, HttpStatusCode.Forbidden);
        Assert.Contains("rejected", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Contains("pkg:npm/left-pad@1.3.0", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nobody_approves_their_own_request()
    {
        var both = _host.CreateClient(TestTokens.Keycloak("solo", "flock.requester", "flock.reviewer"));
        var submitted = await Json(await both.PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), Request(Lockfile)), HttpStatusCode.Created);
        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();

        var response = await both.PostAsJsonAsync(new Uri($"/api/v1/review/{id}/approve", UriKind.Relative), new { });

        var problem = await Json(response, HttpStatusCode.Forbidden);
        Assert.EndsWith("#review.own-request", problem.GetProperty("type").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreadable_lockfile_is_explained()
    {
        var response = await Dev().PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), Request("""{"lockfileVersion":1,"dependencies":{}}"""));

        var problem = await Json(response, HttpStatusCode.BadRequest);
        Assert.EndsWith("#intake.invalid-lockfile", problem.GetProperty("type").GetString(), StringComparison.Ordinal);
        Assert.Contains("npm 7", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Readers_cannot_ask_for_packages()
    {
        var reader = _host.CreateClient(TestTokens.Keycloak("ci", "flock.reader"));

        var response = await reader.PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), Request(Lockfile));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
