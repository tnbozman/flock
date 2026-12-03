using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>The gate and a recorded nuget.org, with Microsoft.Bcl.HashCode 6.0.0 approved.</summary>
public sealed class NuGetGatewayFixture : IAsyncLifetime
{
    public FlockHostFactory Host { get; } = new();

    public async Task InitializeAsync()
    {
        _ = Host.Server;
        await Host.RecordAsync("nuget", "microsoft.bcl.hashcode", "6.0.0", PackageState.Approved, RecordedUpstream.HashCode600Integrity);

        // Approved, but upstream now serves other bytes under the same version.
        Host.NuGet.Route("/v3-flatcontainer/tampered/index.json", () => Json(new JsonObject { ["versions"] = new JsonArray("1.0.0") }));
        Host.NuGet.Bytes("/v3-flatcontainer/tampered/1.0.0/tampered.1.0.0.nupkg", Encoding.UTF8.GetBytes("not what was approved"));
        await Host.RecordAsync("nuget", "tampered", "1.0.0", PackageState.Approved, RecordedUpstream.HashCode600Integrity);

        // Approved, and the feed is down.
        await Host.RecordAsync("nuget", "flaky", "1.0.0", PackageState.Approved, RecordedUpstream.HashCode600Integrity);
        Host.NuGet.Status("/v3-flatcontainer/flaky/index.json", HttpStatusCode.ServiceUnavailable);
    }

    private static HttpResponseMessage Json(JsonNode body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    public Task DisposeAsync()
    {
        Host.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Sprint 7: the NuGet provider's contract through the real host. <c>dotnet restore</c> finds the
/// gate through its service index; an approved version is listed and downloads with a verified hash;
/// an unapproved version is absent and a direct download is denied with a reason; upstream errors are
/// 502, never an allow. NuGet signs in with a personal token as a Basic password.
/// </summary>
public sealed class NuGetGatewayTests(NuGetGatewayFixture fixture) : IClassFixture<NuGetGatewayFixture>
{
    private const string Package = "/nuget/v3-flatcontainer/microsoft.bcl.hashcode/6.0.0/microsoft.bcl.hashcode.6.0.0.nupkg";

    private HttpClient Developer() => fixture.Host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }

    [Fact]
    public async Task The_feed_asks_nuget_for_basic_credentials()
    {
        var response = await fixture.Host.CreateClient().GetAsync(Path("/nuget/v3/index.json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Basic");
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
    }

    [Fact]
    public async Task The_service_index_points_back_at_the_gate()
    {
        var response = await Developer().GetAsync(Path("/nuget/v3/index.json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var index = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var flat = index["resources"]!.AsArray().Single(r => r!["@type"]!.GetValue<string>() == "PackageBaseAddress/3.0.0")!;
        Assert.Equal("/nuget/v3-flatcontainer/", new Uri(flat["@id"]!.GetValue<string>()).AbsolutePath);
        Assert.DoesNotContain(fixture.Host.NuGet.Requests, r => r.StartsWith("/v3/index", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_approved_version_is_listed_and_downloads_with_a_verified_hash()
    {
        var client = Developer();

        var versions = JsonNode.Parse(await client.GetStringAsync(Path("/nuget/v3-flatcontainer/Microsoft.Bcl.HashCode/index.json")))!;
        Assert.Equal(["6.0.0"], versions["versions"]!.AsArray().Select(v => v!.GetValue<string>()));

        var download = await client.GetAsync(Path(Package));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(RecordedUpstream.HashCode600Integrity, RecordedUpstream.Sha512(await download.Content.ReadAsByteArrayAsync()));
    }

    [Fact]
    public async Task An_unapproved_version_is_absent_and_its_download_denied_with_a_reason()
    {
        var versions = await Developer().GetStringAsync(Path("/nuget/v3-flatcontainer/microsoft.bcl.hashcode/index.json"));
        Assert.DoesNotContain("1.1.1", versions, StringComparison.Ordinal);

        var problem = await Problem(await Developer().GetAsync(Path("/nuget/v3-flatcontainer/microsoft.bcl.hashcode/1.1.1/microsoft.bcl.hashcode.1.1.1.nupkg")), HttpStatusCode.Forbidden, "gateway.not-approved");
        Assert.Contains("microsoft.bcl.hashcode@1.1.1 isn't in the flock", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(problem.GetProperty("detail").GetString(), problem.GetProperty("error").GetString());
        Assert.DoesNotContain(fixture.Host.NuGet.Requests, r => r.Contains("1.1.1.nupkg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_package_with_nothing_approved_is_not_in_the_flock()
    {
        await Problem(await Developer().GetAsync(Path("/nuget/v3-flatcontainer/newtonsoft.json/index.json")), HttpStatusCode.NotFound, "gateway.not-in-flock");
    }

    [Fact]
    public async Task Bytes_that_do_not_match_the_approved_hash_are_never_served()
    {
        var download = await Developer().GetAsync(Path("/nuget/v3-flatcontainer/tampered/1.0.0/tampered.1.0.0.nupkg"));

        Assert.Equal(HttpStatusCode.BadGateway, download.StatusCode);
    }

    [Fact]
    public async Task Upstream_failures_are_502_never_an_allow()
    {
        await Problem(await Developer().GetAsync(Path("/nuget/v3-flatcontainer/flaky/index.json")), HttpStatusCode.BadGateway, "gateway.upstream-unavailable");
    }

    [Fact]
    public async Task Search_and_push_are_not_served()
    {
        await Problem(await Developer().GetAsync(Path("/nuget/v3/query?q=json")), HttpStatusCode.NotFound, "gateway.unsupported");
    }

    [Fact]
    public async Task Dotnet_restore_signs_in_with_a_personal_token_as_a_password()
    {
        var created = await Developer().PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "laptop dotnet", days = 30 });
        var token = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        var client = fixture.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"dev:{token}")));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/nuget/v3/index.json"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path(Package))).StatusCode);
    }
}
