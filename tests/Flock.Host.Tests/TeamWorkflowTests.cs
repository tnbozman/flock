using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 7: once teams exist, a request is for a team. That team's leads decide it, and its people hear
/// what happens to the versions it brought in, instead of everyone holding a role. Admins can turn the
/// green tier's auto-approval off from the Settings screen.
/// </summary>
public sealed class TeamWorkflowTests : IAsyncLifetime
{
    private const string LeftPad120 = "sha512-OQadpCyFCT/VLniZQgym8d3/ofIJtuZyw2ibsVeIUOexKgW/osn8+mMFJbwGMPeDC4GnLzD8q115WPCDx4YRWg==";
    private readonly FlockHostFactory _host = new();
    private string _payments = string.Empty;
    private string _platform = string.Empty;

    public async Task InitializeAsync()
    {
        _host.Settings["Identity:Scim:Provider"] = "keycloak";
        _ = _host.Server;
        var keeper = _host.CreateClient(TestTokens.Keycloak("keeper", "flock.super-admin"));
        var token = (await (await keeper.PostAsJsonAsync(Path("/api/v1/provisioning/tokens"), new { name = "scim", days = 30 })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        var scim = _host.CreateClient();
        scim.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        async Task<string> Person(string subject)
        {
            var body = new JsonObject { ["userName"] = $"{subject}@example.com", ["externalId"] = subject, ["active"] = true, ["displayName"] = $"Keycloak {subject}" };
            var created = await scim.PostAsync(Path("/scim/v2/Users"), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/scim+json"));
            return JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        }

        async Task<string> Team(string name, params string[] members)
        {
            var body = new JsonObject { ["displayName"] = name, ["members"] = new JsonArray([.. members.Select(m => (JsonNode)new JsonObject { ["value"] = m })]) };
            var created = await scim.PostAsync(Path("/scim/v2/Groups"), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/scim+json"));
            return JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        }

        var (dev, lead, otherLead, polyglot) = (await Person("dev"), await Person("lead"), await Person("lead2"), await Person("poly"));
        _payments = await Team("Payments", dev, lead, polyglot);
        _platform = await Team("Platform", otherLead, polyglot);
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private HttpClient Lead() => _host.CreateClient(TestTokens.Keycloak("lead", "flock.reader", "flock.team-lead"));

    private HttpClient OtherLead() => _host.CreateClient(TestTokens.Keycloak("lead2", "flock.reader", "flock.team-lead"));

    private static string LeftPad(string version, string integrity) =>
        "{\"lockfileVersion\":3,\"packages\":{\"\":{\"dependencies\":{\"left-pad\":\"" + version + "\"}}," +
        "\"node_modules/left-pad\":{\"version\":\"" + version + "\",\"resolved\":\"https://registry.npmjs.org/left-pad/-/left-pad-" + version + ".tgz\"," +
        "\"integrity\":\"" + integrity + "\"}}}";

    private static object Request(string lockfile, string? teamId = null) =>
        new { ecosystem = "npm", project = "billing-web", justification = "Padding invoice numbers", lockfile, teamId };

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private async Task<JsonElement> SubmitNewPackageAsync(HttpClient client, string? teamId = null) =>
        await Json(await client.PostAsJsonAsync(Path("/api/v1/requests"), Request(LeftPad("1.3.0", RecordedUpstream.LeftPad130Integrity), teamId)), HttpStatusCode.Created);

    [Fact]
    public async Task A_request_is_for_the_requesters_team_and_only_its_leads_decide_it()
    {
        var submitted = await SubmitNewPackageAsync(Dev());
        var id = submitted.GetProperty("summary").GetProperty("id").GetString();
        Assert.Equal("Payments", submitted.GetProperty("summary").GetProperty("teamName").GetString());
        Assert.Equal("Pending", submitted.GetProperty("summary").GetProperty("status").GetString());

        var refused = await Json(await OtherLead().PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "Looks fine" }), HttpStatusCode.Forbidden);
        Assert.Contains("Payments", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);

        var approved = await Json(await Lead().PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "Looks fine" }), HttpStatusCode.OK);
        Assert.Equal("Approved", approved.GetProperty("summary").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Someone_in_several_teams_says_which_one_a_request_is_for()
    {
        var poly = _host.CreateClient(TestTokens.Keycloak("poly", "flock.reader", "flock.developer"));

        var refused = await Json(await poly.PostAsJsonAsync(Path("/api/v1/requests"), Request(LeftPad("1.3.0", RecordedUpstream.LeftPad130Integrity))), HttpStatusCode.BadRequest);
        Assert.Contains("intake.team-required", refused.GetProperty("type").GetString(), StringComparison.Ordinal);

        var submitted = await SubmitNewPackageAsync(poly, _platform);
        Assert.Equal("Platform", submitted.GetProperty("summary").GetProperty("teamName").GetString());

        var notMine = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Request(LeftPad("1.3.0", RecordedUpstream.LeftPad130Integrity), _platform)), HttpStatusCode.BadRequest);
        Assert.Contains("intake.not-in-team", notMine.GetProperty("type").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_waiting_request_notifies_its_own_teams_leads_only()
    {
        var submitted = await SubmitNewPackageAsync(Dev());
        var id = submitted.GetProperty("summary").GetProperty("id").GetString();

        var mine = await Lead().GetFromJsonAsync<JsonElement>(Path("/api/v1/notifications"));
        var theirs = await OtherLead().GetFromJsonAsync<JsonElement>(Path("/api/v1/notifications"));

        Assert.Contains(mine.GetProperty("items").EnumerateArray(), n => n.GetProperty("subject").GetString() == id);
        Assert.DoesNotContain(theirs.GetProperty("items").EnumerateArray(), n => n.GetProperty("subject").GetString() == id);
    }

    [Fact]
    public async Task A_quarantine_tells_the_team_that_asked_for_the_version()
    {
        var submitted = await SubmitNewPackageAsync(Dev());
        var id = submitted.GetProperty("summary").GetProperty("id").GetString();
        await Json(await Lead().PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "ok" }), HttpStatusCode.OK);

        // Someone else in Payments who never asked for it hears, through the team.
        var poly = _host.CreateClient(TestTokens.Keycloak("poly", "flock.reader", "flock.developer"));
        var cyber = _host.CreateClient(TestTokens.Keycloak("cyber", "flock.reader", "flock.cyber-lead"));
        _host.Feeds.Route("/v1/querybatch", () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"results\":[{\"vulns\":[{\"id\":\"GHSA-f1ck-kev0-0001\",\"modified\":\"2026-11-30T12:00:00Z\"}]}]}", Encoding.UTF8, "application/json"),
        });
        await Json(await cyber.PostAsync(Path("/api/v1/advisories/scan"), null), HttpStatusCode.OK);

        var inbox = await poly.GetFromJsonAsync<JsonElement>(Path("/api/v1/notifications"));
        Assert.Contains(inbox.GetProperty("items").EnumerateArray(), n => n.GetProperty("kind").GetString() == "quarantined"
            && n.GetProperty("subject").GetString() == "pkg:npm/left-pad@1.3.0");
        var outsider = await OtherLead().GetFromJsonAsync<JsonElement>(Path("/api/v1/notifications"));
        Assert.DoesNotContain(outsider.GetProperty("items").EnumerateArray(), n => n.GetProperty("kind").GetString() == "quarantined");
    }

    [Fact]
    public async Task An_admin_turns_green_auto_approval_off_and_a_team_lead_decides_instead()
    {
        await _host.RecordAsync("npm", "left-pad", "1.2.0", PackageState.Approved, LeftPad120);
        var admin = _host.CreateClient(TestTokens.Keycloak("admin", "flock.admin"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Lead().PutAsJsonAsync(Path("/api/v1/settings/review"), new { autoApproveGreen = false })).StatusCode);

        var changed = await Json(await admin.PutAsJsonAsync(Path("/api/v1/settings/review"), new { autoApproveGreen = false }), HttpStatusCode.OK);
        Assert.False(changed.GetProperty("autoApproveGreen").GetBoolean());
        Assert.Equal("Keycloak admin", changed.GetProperty("updatedBy").GetString());

        var submitted = await SubmitNewPackageAsync(Dev());
        Assert.Equal("Green", submitted.GetProperty("items")[0].GetProperty("evidence").GetProperty("tier").GetString());
        Assert.Equal("Pending", submitted.GetProperty("summary").GetProperty("status").GetString());

        await Json(await admin.PutAsJsonAsync(Path("/api/v1/settings/review"), new { autoApproveGreen = true }), HttpStatusCode.OK);
    }
}
