using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 8: images join the flock the way packages do. A developer asks for images pinned by digest
/// (a Dockerfile, compose file or list), the vet check scans each with Trivy, and a team lead decides.
/// A quarantined version, image or package, says how to get out: its fix path.
/// </summary>
public sealed class ImageVetCheckTests : IAsyncLifetime
{
    private const string LeftPad113 = "sha512-m3z9QHpSXmd2H8Z5jnSXbGONPty4dFQfH1QpGgivzrEzICgsi50j9S+aGc77EaLoHpbw0BzP5+k1pp2UajTRuw==";
    private const string HelloWorld = "docker.io/library/hello-world";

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

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private static object Images(string lockfile) =>
        new { ecosystem = "oci", project = "hello-service", justification = "Smoke-test container", lockfile };

    [Fact]
    public async Task An_image_pinned_by_digest_is_requested_scanned_approved_and_pulled()
    {
        var dockerfile = $"FROM hello-world@{RecordedUpstream.HelloWorldIndex}\nFROM nginx:1.27\n";

        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Images(dockerfile)), HttpStatusCode.Created);
        var item = submitted.GetProperty("items")[0];
        Assert.Equal(HelloWorld, item.GetProperty("name").GetString());
        Assert.Equal(RecordedUpstream.HelloWorldIndex, item.GetProperty("version").GetString());
        Assert.Equal("Amber", item.GetProperty("evidence").GetProperty("tier").GetString());
        Assert.Contains(submitted.GetProperty("skipped").EnumerateArray(), s => s.GetString()!.StartsWith("nginx:1.27 is named by tag", StringComparison.Ordinal));
        Assert.Contains(_host.Trivy.Requests, r => r == $"/{HelloWorld}@{RecordedUpstream.HelloWorldIndex}");

        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();
        await Json(await Lead().PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "Docker official image, scanned clean." }), HttpStatusCode.OK);

        var status = await Json(await Dev().GetAsync(Path($"/api/v1/status?purl=pkg:oci/docker.io/library/hello-world@{Uri.EscapeDataString(RecordedUpstream.HelloWorldIndex)}")), HttpStatusCode.OK);
        Assert.Equal("Approved", status.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Dev().GetAsync(Path($"/v2/oci/{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}"))).StatusCode);
    }

    [Fact]
    public async Task A_list_with_nothing_flock_can_request_says_why_each_image_was_left_out()
    {
        var list = $"FROM nginx:1.27\nimage: registry.unknown.example/acme/app@{RecordedUpstream.HelloWorldIndex}\n";

        var refused = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Images(list)), HttpStatusCode.BadRequest);

        var detail = refused.GetProperty("detail").GetString()!;
        Assert.Contains("nothing to bring into the flock", detail, StringComparison.Ordinal);
        Assert.Contains("nginx:1.27 is named by tag", detail, StringComparison.Ordinal);
        Assert.Contains("registry.unknown.example/acme/app@", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Trivy_findings_in_an_image_make_it_red_and_name_the_packages_inside()
    {
        _host.Trivy.Report($"{HelloWorld}@{RecordedUpstream.HelloWorldIndex}", RecordedUpstream.Fixture("oci", "trivy-report.json"));

        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Images($"{HelloWorld}@{RecordedUpstream.HelloWorldIndex}")), HttpStatusCode.Created);

        var evidence = submitted.GetProperty("items")[0].GetProperty("evidence");
        Assert.Equal("Red", evidence.GetProperty("tier").GetString());
        var advisory = evidence.GetProperty("advisories").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "CVE-2099-1000");
        Assert.Equal("https://avd.aquasec.com/nvd/cve-2099-1000", advisory.GetProperty("url").GetString());
        Assert.Equal(
            ["libcrypto3 3.3.1-r0 (fixed in 3.3.2-r0)", "libssl3 3.3.1-r0 (fixed in 3.3.2-r0)"],
            advisory.GetProperty("in").EnumerateArray().Select(c => c.GetString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task When_trivy_cant_scan_an_image_nothing_is_approved()
    {
        _host.Trivy.Status($"/{HelloWorld}@{RecordedUpstream.HelloWorldIndex}", HttpStatusCode.InternalServerError);

        var response = await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Images($"{HelloWorld}@{RecordedUpstream.HelloWorldIndex}"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
    }

    [Fact]
    public async Task A_quarantined_image_shows_how_to_rebuild_it()
    {
        await _host.RecordAsync("oci", HelloWorld, RecordedUpstream.HelloWorldIndex, PackageState.Approved, OciGatewayFixture.Integrity(RecordedUpstream.HelloWorldIndex));
        _host.Trivy.Report($"{HelloWorld}@{RecordedUpstream.HelloWorldIndex}", RecordedUpstream.Fixture("oci", "trivy-report.json"));
        await Json(await Cyber().PostAsync(Path("/api/v1/advisories/scan"), null), HttpStatusCode.OK);

        var purl = $"pkg:oci/docker.io/library/hello-world@{Uri.EscapeDataString(RecordedUpstream.HelloWorldIndex)}";
        var path = await Json(await Dev().GetAsync(Path($"/api/v1/advisories/fix-path?purl={Uri.EscapeDataString(purl)}")), HttpStatusCode.OK);
        Assert.Equal("Rebuild", path.GetProperty("kind").GetString());
        Assert.Equal("apk upgrade --no-cache libcrypto3 libssl3", path.GetProperty("command").GetString());
        Assert.Contains("libssl3 to 3.3.2-r0", path.GetProperty("summary").GetString(), StringComparison.Ordinal);
        Assert.Contains("Nothing fixes CVE-2099-1001 yet", path.GetProperty("summary").GetString(), StringComparison.Ordinal);

        // docker pull is refused, and says the same.
        var denied = await Json(await Dev().GetAsync(Path($"/v2/oci/{HelloWorld}/manifests/{RecordedUpstream.HelloWorldIndex}")), HttpStatusCode.Forbidden);
        var detail = denied.GetProperty("errors")[0].GetProperty("message").GetString();
        Assert.Contains("in quarantine", detail, StringComparison.Ordinal);
        Assert.Contains("Fix: Rebuild the image", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_quarantined_package_points_at_the_fixed_version_already_in_the_flock()
    {
        await _host.RecordAsync("npm", "left-pad", "1.1.3", PackageState.Approved, LeftPad113);
        await _host.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
        await Json(await Cyber().PostAsync(Path("/api/v1/advisories/scan"), null), HttpStatusCode.OK);

        var path = await Json(await Dev().GetAsync(Path("/api/v1/advisories/fix-path?purl=pkg:npm/left-pad@1.1.3")), HttpStatusCode.OK);
        Assert.Equal("Upgrade", path.GetProperty("kind").GetString());
        Assert.Equal("pkg:npm/left-pad@1.3.0", path.GetProperty("target").GetString());
        Assert.Equal("InFlock", path.GetProperty("standing").GetString());
        Assert.Equal("npm install left-pad@1.3.0", path.GetProperty("command").GetString());
        Assert.Equal("Unknown", path.GetProperty("reachability").GetString());
        Assert.Equal("1.2.0", path.GetProperty("advisories")[0].GetProperty("fixedIn").GetString());

        var denied = await Json(await Dev().GetAsync(Path("/npm/left-pad/-/left-pad-1.1.3.tgz")), HttpStatusCode.Forbidden);
        Assert.Contains("Fix: Upgrade to left-pad@1.3.0: it fixes GHSA-f1ck-kev0-0001 and is already in the flock. (npm install left-pad@1.3.0)",
            denied.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reachability_comes_from_how_the_requesting_projects_use_it()
    {
        // A tree where left-pad 1.1.3 comes in through another package, approved before its advisory was known.
        const string lockfile = "{\"lockfileVersion\":3,\"packages\":{\"\":{\"dependencies\":{\"@types/node\":\"22.0.0\"}}," +
            "\"node_modules/left-pad\":{\"version\":\"1.1.3\",\"integrity\":\"" + LeftPad113 + "\"}}}";
        await _host.RecordAsync("npm", "left-pad", "1.1.3", PackageState.Approved, LeftPad113);
        await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), new { ecosystem = "npm", project = "billing-web", justification = "Invoices", lockfile }), HttpStatusCode.Created);

        var path = await Json(await Dev().GetAsync(Path("/api/v1/advisories/fix-path?purl=pkg:npm/left-pad@1.1.3")), HttpStatusCode.OK);

        Assert.Equal("Transitive", path.GetProperty("reachability").GetString());
        Assert.Equal(["billing-web"], path.GetProperty("projects").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal("NotRequested", path.GetProperty("standing").GetString());
        Assert.Equal("npm pkg set \"overrides.left-pad=1.2.0\" && npm install", path.GetProperty("command").GetString());
    }
}
