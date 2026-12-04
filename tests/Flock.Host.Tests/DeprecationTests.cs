using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 14: a version its maintainers deprecated is still served (deprecation is a warning, not a withdrawal), but
/// the head count records it, and an application that ships it fails <c>supplychain.app.no_unsupported_components</c>
/// until it moves off it or upstream lifts the deprecation.
/// </summary>
public sealed class DeprecationTests : IAsyncLifetime
{
    private readonly FlockHostFactory _host = new();

    public async Task InitializeAsync()
    {
        _ = _host.Server;
        await _host.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private HttpClient Admin() => _host.CreateClient(TestTokens.Keycloak("admin", "flock.reader", "flock.admin"));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private static JsonElement Check(JsonElement status, string id) =>
        status.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);

    [Fact]
    public async Task An_application_shipping_a_deprecated_version_fails_until_upstream_lifts_it()
    {
        await Json(await Admin().PostAsJsonAsync(Path("/api/v1/groups"), new { key = "billing", name = "Billing", kind = "application", criticality = "medium", projects = new[] { "billing-web" } }), HttpStatusCode.Created);
        var sbom = new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.6",
            ["components"] = new JsonArray(new JsonObject { ["type"] = "library", ["purl"] = "pkg:npm/left-pad@1.3.0" }),
        }.ToJsonString();
        await Json(await Admin().PostAsync(Path("/api/v1/applications/billing/sboms?version=2.0.0"), new StringContent(sbom, Encoding.UTF8, "application/vnd.cyclonedx+json")), HttpStatusCode.Created);
        var before = await Json(await Dev().GetAsync(Path("/api/v1/applications/billing/status")), HttpStatusCode.OK);
        Assert.Equal("pass", Check(before, "supplychain.app.no_unsupported_components").GetProperty("outcome").GetString());

        // The head count finds npm's deprecation of left-pad 1.3.0.
        var count = await Json(await Admin().PostAsync(Path("/api/v1/head-count"), null), HttpStatusCode.OK);
        Assert.Equal(["pkg:npm/left-pad@1.3.0"], count.GetProperty("deprecated").EnumerateArray().Select(d => d.GetString()));

        // It's still served, and its status says it's deprecated and what its maintainers said.
        var package = await Json(await Dev().GetAsync(Path("/api/v1/status?purl=pkg:npm/left-pad@1.3.0")), HttpStatusCode.OK);
        Assert.Equal("Approved", package.GetProperty("state").GetString());
        Assert.Equal("use String.prototype.padStart()", package.GetProperty("deprecated").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Dev().GetAsync(Path("/npm/left-pad"))).StatusCode);

        // Billing ships it, so it fails the unsupported components check, and says which and why.
        var after = await Json(await Dev().GetAsync(Path("/api/v1/applications/billing/status")), HttpStatusCode.OK);
        var unsupported = Check(after, "supplychain.app.no_unsupported_components");
        Assert.Equal("fail", unsupported.GetProperty("outcome").GetString());
        Assert.Equal(1, unsupported.GetProperty("counts").GetProperty("deprecated").GetInt32());
        var component = after.GetProperty("unsupported").EnumerateArray().Single();
        Assert.Equal("pkg:npm/left-pad@1.3.0", component.GetProperty("purl").GetString());
        Assert.Equal("deprecated", component.GetProperty("why").GetString());
        Assert.Equal("use String.prototype.padStart()", component.GetProperty("detail").GetString());

        // The deprecation is in the audit trail.
        var trail = await Json(await Admin().GetAsync(Path("/api/v1/insights/audit?type=flock.catalogue.version-deprecated")), HttpStatusCode.OK);
        Assert.Contains(trail.GetProperty("entries").EnumerateArray(), e => e.GetProperty("summary").GetString()!.Contains("left-pad@1.3.0", StringComparison.Ordinal));

        // Upstream lifts the deprecation: the next head count clears it.
        _host.Upstream.Route("/left-pad", () =>
        {
            var packument = JsonNode.Parse(File.ReadAllText(RecordedUpstream.Fixture("npm", "left-pad.json")))!.AsObject();
            foreach (var (_, version) in packument["versions"]!.AsObject())
            {
                version!.AsObject().Remove("deprecated");
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(packument.ToJsonString(), Encoding.UTF8, "application/json") };
        });
        var again = await Json(await Admin().PostAsync(Path("/api/v1/head-count"), null), HttpStatusCode.OK);
        Assert.Empty(again.GetProperty("deprecated").EnumerateArray());
        var cleared = await Json(await Dev().GetAsync(Path("/api/v1/status?purl=pkg:npm/left-pad@1.3.0")), HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("deprecated").ValueKind);
        var lifted = await Json(await Dev().GetAsync(Path("/api/v1/applications/billing/status")), HttpStatusCode.OK);
        Assert.Equal("pass", Check(lifted, "supplychain.app.no_unsupported_components").GetProperty("outcome").GetString());
    }
}
