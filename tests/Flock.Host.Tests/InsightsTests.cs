using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 10's demo, kept as a regression test: a developer asks for a tree and a team lead turns it
/// away. Insights saw it all through events: everyone sees the dashboard, an admin replays a looser rule
/// and is shown the tree it would have let in, and a cyber lead reads who did what in the audit trail.
/// </summary>
public sealed class InsightsTests : IAsyncLifetime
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

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private HttpClient Lead() => _host.CreateClient(TestTokens.Keycloak("shepherd", "flock.reader", "flock.team-lead"));

    private HttpClient Admin() => _host.CreateClient(TestTokens.Keycloak("admin", "flock.admin"));

    private HttpClient Cyber() => _host.CreateClient(TestTokens.Keycloak("cy", "flock.cyber-lead"));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    [Fact]
    public async Task A_rejected_tree_shows_on_the_dashboard_in_a_replay_and_in_the_audit_trail()
    {
        var lockfile = await File.ReadAllTextAsync(RecordedUpstream.Fixture("npm", "package-lock.json"));
        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), new { ecosystem = "npm", project = "billing-web", justification = "Padding invoice numbers", lockfile }), HttpStatusCode.Created);
        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();
        await Json(await Lead().PostAsJsonAsync(Path($"/api/v1/review/{id}/reject"), new { reason = "Write the padding ourselves", alternative = (string?)null }), HttpStatusCode.OK);

        // Everyone with a role sees the dashboard.
        var dashboard = await Json(await Dev().GetAsync(Path("/api/v1/insights/dashboard?days=7")), HttpStatusCode.OK);
        Assert.Equal(1, dashboard.GetProperty("requests").GetProperty("submitted").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("requests").GetProperty("rejected").GetInt32());
        Assert.Equal("npm", dashboard.GetProperty("byEcosystem")[0].GetProperty("ecosystem").GetString());
        Assert.Equal(3, dashboard.GetProperty("tiers").EnumerateObject().Sum(t => t.Value.GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, (await Dev().GetAsync(Path("/api/v1/insights/dashboard?days=400"))).StatusCode);

        // Only admins replay rules; a rule auto-approving every tier would have let the rejected tree in.
        var rule = new { tiers = new[] { "green", "amber", "red" }, days = 90 };
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().PostAsJsonAsync(Path("/api/v1/insights/replay"), rule)).StatusCode);
        var replay = await Json(await Admin().PostAsJsonAsync(Path("/api/v1/insights/replay"), rule), HttpStatusCode.OK);
        Assert.Equal(1, replay.GetProperty("wouldAutoApprove").GetInt32());
        var letIn = replay.GetProperty("wouldHaveLetIn")[0];
        Assert.Equal(id, letIn.GetProperty("requestId").GetGuid());
        Assert.Equal("Write the padding ourselves", letIn.GetProperty("reason").GetString());
        var bad = await Json(await Admin().PostAsJsonAsync(Path("/api/v1/insights/replay"), new { tiers = Array.Empty<string>() }), HttpStatusCode.BadRequest);
        Assert.EndsWith("#insights.invalid-rule", bad.GetProperty("type").GetString(), StringComparison.Ordinal);

        // A changed review policy is audited too.
        await Json(await Admin().PutAsJsonAsync(Path("/api/v1/settings/review"), new { autoApproveGreen = false }), HttpStatusCode.OK);

        // Cyber leads and admins read the audit trail; developers don't.
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().GetAsync(Path("/api/v1/insights/audit"))).StatusCode);
        var trail = await Json(await Cyber().GetAsync(Path($"/api/v1/insights/audit?subject={id}")), HttpStatusCode.OK);
        var entries = trail.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(
            ["flock.catalogue.versions-changed.v1", "flock.intake.request-submitted.v1", "flock.review.tree-rejected.v1"],
            entries.Select(e => e.GetProperty("type").GetString()).Order(StringComparer.Ordinal));
        Assert.Equal("flock.intake.request-submitted.v1", entries[^1].GetProperty("type").GetString());
        Assert.Equal("Keycloak shepherd", entries.Single(e => e.GetProperty("type").GetString() == "flock.review.tree-rejected.v1").GetProperty("actor").GetString());
        var policy = await Json(await Cyber().GetAsync(Path("/api/v1/insights/audit?type=flock.review.policy")), HttpStatusCode.OK);
        Assert.Equal("Keycloak admin set the review policy auto-approve-green to false.", policy.GetProperty("entries")[0].GetProperty("summary").GetString());

        var csv = await Admin().GetAsync(Path("/api/v1/insights/audit.csv?type=flock.review."));
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Write the padding ourselves", await csv.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
