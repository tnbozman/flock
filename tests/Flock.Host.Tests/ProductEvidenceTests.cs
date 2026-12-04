using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Catalogue.Contracts;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 13's demo, kept as a regression test. An admin registers Payments, an internet-facing application built
/// from github.com/acme/payments-api. Its release pipeline records 1.0.0's SBOM with the job's own GitHub Actions
/// token: no secret, and only for applications that list that repository. A fix for @types/node 22.1.0 is
/// available; fifteen days later it's still not deployed, so a GRC collector sees an overdue fix and a failed
/// <c>supplychain.app.fixes_in_window</c>. Release 1.1.0 takes the fix, the finding closes, and its VEX says so.
/// </summary>
public sealed class ProductEvidenceTests : IAsyncLifetime
{
    private readonly FlockHostFactory _host = new();

    public async Task InitializeAsync()
    {
        _ = _host.Server;
        await _host.RecordAsync("npm", "@types/node", "22.1.0", PackageState.Approved, "sha512-old");
        await _host.RecordAsync("npm", "@types/node", "22.2.0", PackageState.Approved, "sha512-new");
        await _host.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, "sha512-pad");
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private HttpClient Admin() => _host.CreateClient(TestTokens.Keycloak("admin", "flock.admin"));

    private HttpClient Collector() => _host.CreateClient(TestTokens.Keycloak("service-account-evidence-hound", "flock.evidence-collector"));

    private HttpClient Ci(string repository) => _host.CreateClient(TestTokens.GitHubActions(repository));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static StringContent Sbom(string version, params string[] purls) => new(new JsonObject
    {
        ["bomFormat"] = "CycloneDX",
        ["specVersion"] = "1.6",
        ["metadata"] = new JsonObject { ["component"] = new JsonObject { ["type"] = "application", ["name"] = "payments-api", ["version"] = version } },
        ["components"] = new JsonArray([.. purls.Select(p => (JsonNode)new JsonObject { ["type"] = "library", ["purl"] = p })]),
    }.ToJsonString(), Encoding.UTF8, "application/vnd.cyclonedx+json");

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private static string Outcome(JsonElement status, string id) =>
        status.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id).GetProperty("outcome").GetString()!;

    [Fact]
    public async Task A_fix_out_for_15_days_on_an_internet_facing_app_is_overdue_until_a_release_takes_it()
    {
        var payments = new { key = "payments", name = "Payments", kind = "application", criticality = "high", internetFacing = true, environments = new[] { "production" }, projects = new[] { "payments-api" }, repositories = new[] { "github.com/acme/payments-api" } };
        await Json(await Admin().PostAsJsonAsync(Path("/api/v1/groups"), payments), HttpStatusCode.Created);
        const string Sboms = "/api/v1/applications/payments/sboms";

        // Only the application's own pipeline records its releases; a developer can't, and another repository's can't.
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().PostAsync(Path(Sboms), Sbom("1.0.0", "pkg:npm/left-pad@1.3.0"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Ci("acme/cards").PostAsync(Path(Sboms), Sbom("1.0.0", "pkg:npm/left-pad@1.3.0"))).StatusCode);
        await Json(await Ci("acme/payments-api").PostAsync(Path(Sboms), new StringContent("""{"spdxVersion":"SPDX-2.3"}""")), HttpStatusCode.BadRequest);
        var recorded = await Json(await Ci("acme/payments-api").PostAsync(Path(Sboms), Sbom("1.0.0", "pkg:npm/%40types/node@22.1.0", "pkg:npm/left-pad@1.3.0")), HttpStatusCode.Created);
        Assert.Equal("production", recorded.GetProperty("environment").GetString());
        Assert.Equal("github.com/acme/payments-api", recorded.GetProperty("recordedBy").GetString());

        // A workload identity is never a person: the token's roles are ignored, so it can't read or change anything else.
        Assert.Equal(HttpStatusCode.Forbidden, (await Ci("acme/payments-api").GetAsync(Path("/api/v1/applications/payments/status"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Ci("acme/payments-api").GetAsync(Path("/api/v1/groups"))).StatusCode);
        using (var providers = _host.CreateClient())
        {
            var signIn = await Json(await providers.GetAsync(Path("/api/v1/auth/providers")), HttpStatusCode.OK);
            Assert.DoesNotContain("github", signIn.EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        }

        // Day one: a fix is out and the window is open. Everyone with a role sees it; the collector reads it as evidence.
        var first = await Json(await Collector().GetAsync(Path("/api/v1/evidence/applications/payments/status")), HttpStatusCode.OK);
        Assert.Equal("flock.evidence.application/v1", first.GetProperty("schema").GetString());
        var finding = first.GetProperty("findings").EnumerateArray().Single();
        Assert.Equal("in-window", finding.GetProperty("state").GetString());
        Assert.Equal("22.2.0", finding.GetProperty("fixedIn").GetString());
        Assert.Equal("pass", Outcome(first, "supplychain.app.fixes_in_window"));
        Assert.Equal("pass", Outcome(first, "supplychain.app.components_approved"));
        await Json(await Dev().GetAsync(Path("/api/v1/applications/payments/status")), HttpStatusCode.OK);

        // Fifteen days on, nothing has shipped: two weeks is an internet-facing application's window.
        _host.Clock.Offset = TimeSpan.FromDays(15);
        var late = await Json(await Collector().GetAsync(Path("/api/v1/evidence/applications/payments/status")), HttpStatusCode.OK);
        Assert.Equal("overdue", late.GetProperty("findings")[0].GetProperty("state").GetString());
        Assert.Equal("fail", Outcome(late, "supplychain.app.fixes_in_window"));
        Assert.Equal(1, late.GetProperty("summary").GetProperty("overdue").GetInt32());

        // 1.1.0 takes the fix: the finding closes, and the release's VEX records it resolved.
        await Json(await Ci("acme/payments-api").PostAsync(Path(Sboms), Sbom("1.1.0", "pkg:npm/%40types/node@22.2.0", "pkg:npm/left-pad@1.3.0")), HttpStatusCode.Created);
        var now = await Json(await Collector().GetAsync(Path("/api/v1/evidence/applications/payments/status")), HttpStatusCode.OK);
        Assert.Empty(now.GetProperty("findings").EnumerateArray());
        Assert.Equal("pass", Outcome(now, "supplychain.app.fixes_in_window"));
        Assert.Equal(["1.1.0", "1.0.0"], now.GetProperty("releases").EnumerateArray().Select(r => r.GetProperty("version").GetString()));
        var vexResponse = await Collector().GetAsync(Path("/api/v1/evidence/applications/payments/releases/1.1.0/vex"));
        Assert.Equal("application/vnd.cyclonedx+json", vexResponse.Content.Headers.ContentType?.MediaType);
        var vex = await Json(vexResponse, HttpStatusCode.OK);
        var resolved = vex.GetProperty("vulnerabilities").EnumerateArray().Single();
        Assert.Equal("GHSA-f1ck-mod0-0002", resolved.GetProperty("id").GetString());
        Assert.Equal("resolved", resolved.GetProperty("analysis").GetProperty("state").GetString());

        // The schema is public; the release and the exposure change are in the audit trail.
        using var anonymous = _host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(Path("/api/v1/evidence/schemas/application-v1.json"))).StatusCode);
        var trail = await Json(await Admin().GetAsync(Path("/api/v1/insights/audit?type=flock.assurance.release")), HttpStatusCode.OK);
        Assert.Contains(trail.GetProperty("entries").EnumerateArray(), e => e.GetProperty("summary").GetString()!.Contains("recorded release 1.1.0 of payments in production", StringComparison.Ordinal));
    }
}
