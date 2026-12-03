using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Catalogue.Contracts;
using Flock.Providers.PyPI;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>The gate and a recorded Python Package Index, with six 1.17.0 approved.</summary>
public sealed class PyPIGatewayFixture : IAsyncLifetime
{
    public FlockHostFactory Host { get; } = new();

    public static readonly string Six1170 = PyPIProvider.ReleaseDigest([RecordedUpstream.Six1170WheelSha256, RecordedUpstream.Six1170SdistSha256]).ToString();

    public async Task InitializeAsync()
    {
        _ = Host.Server;
        await Host.RecordAsync("pypi", "six", "1.17.0", PackageState.Approved, Six1170);

        // Approved, but the wheel's bytes upstream will be swapped for something else.
        Host.PyPI.Bytes("/packages/tampered/tampered-1.0.0-py3-none-any.whl", Encoding.UTF8.GetBytes("not what was approved"));
        Host.PyPI.Route("/simple/tampered/", () => Page("tampered", "1.0.0", "https://files.pythonhosted.org/packages/tampered/tampered-1.0.0-py3-none-any.whl", new string('a', 64)));
        await Host.RecordAsync("pypi", "tampered", "1.0.0", PackageState.Approved, PyPIProvider.ReleaseDigest([new string('a', 64)]).ToString());

        // Approved, and the index is down.
        await Host.RecordAsync("pypi", "flaky", "1.0.0", PackageState.Approved, Six1170);
        Host.PyPI.Status("/simple/flaky/", HttpStatusCode.ServiceUnavailable);
    }

    private static HttpResponseMessage Page(string name, string version, string url, string sha256) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(new JsonObject
            {
                ["meta"] = new JsonObject { ["api-version"] = "1.1" },
                ["name"] = name,
                ["versions"] = new JsonArray(version),
                ["files"] = new JsonArray(new JsonObject
                {
                    ["filename"] = $"{name}-{version}-py3-none-any.whl",
                    ["url"] = url,
                    ["hashes"] = new JsonObject { ["sha256"] = sha256 },
                    ["yanked"] = false,
                }),
            }.ToJsonString(), Encoding.UTF8, "application/vnd.pypi.simple.v1+json"),
        };

    public Task DisposeAsync()
    {
        Host.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Sprint 6: the PyPI provider's contract through the real host. An approved release is visible and
/// its files download with verified hashes; an unapproved release is absent and a direct download is
/// denied with a reason; upstream errors are 502, never an allow. pip signs in with a personal token.
/// </summary>
public sealed class PyPIGatewayTests(PyPIGatewayFixture fixture) : IClassFixture<PyPIGatewayFixture>
{
    private const string Json = "application/vnd.pypi.simple.v1+json";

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
    public async Task The_index_needs_a_signed_in_reader()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Host.CreateClient().GetAsync(Path("/pypi/simple/six/"))).StatusCode);
    }

    [Fact]
    public async Task An_approved_release_is_listed_and_its_wheel_downloads_with_a_verified_hash()
    {
        var client = Developer();
        using var request = new HttpRequestMessage(HttpMethod.Get, Path("/pypi/simple/six/"));
        request.Headers.Accept.ParseAdd(Json);

        var page = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(Json, page.Content.Headers.ContentType?.MediaType);
        var body = JsonNode.Parse(await page.Content.ReadAsStringAsync())!;
        Assert.Equal(["1.17.0"], body["versions"]!.AsArray().Select(v => v!.GetValue<string>()));
        var wheel = body["files"]!.AsArray().Single(f => f!["filename"]!.GetValue<string>().EndsWith(".whl", StringComparison.Ordinal))!;
        var link = new Uri(wheel["url"]!.GetValue<string>());
        Assert.Equal("/pypi/files/six/1.17.0/six-1.17.0-py2.py3-none-any.whl", link.AbsolutePath);

        var download = await client.GetAsync(Path(link.AbsolutePath));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(RecordedUpstream.Six1170WheelSha256, Convert.ToHexStringLower(SHA256.HashData(await download.Content.ReadAsByteArrayAsync())));
    }

    [Fact]
    public async Task Pip_without_json_gets_the_html_page()
    {
        var page = await Developer().GetAsync(Path("/pypi/simple/Six/"));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("six-1.17.0-py2.py3-none-any.whl#sha256=", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unapproved_release_is_absent_and_its_download_denied_with_a_reason()
    {
        var page = await (await Developer().GetAsync(Path("/pypi/simple/six/"))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("1.16.0", page, StringComparison.Ordinal);

        var problem = await Problem(await Developer().GetAsync(Path("/pypi/files/six/1.16.0/six-1.16.0-py2.py3-none-any.whl")), HttpStatusCode.Forbidden, "gateway.not-approved");
        Assert.Contains("six@1.16.0 isn't in the flock", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Host.PyPI.Requests, r => r.Contains("six-1.16.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_project_with_nothing_approved_is_not_in_the_flock()
    {
        await Problem(await Developer().GetAsync(Path("/pypi/simple/requests/")), HttpStatusCode.NotFound, "gateway.not-in-flock");
    }

    [Fact]
    public async Task Bytes_that_do_not_match_the_listed_hash_are_never_served()
    {
        var download = await Developer().GetAsync(Path("/pypi/files/tampered/1.0.0/tampered-1.0.0-py3-none-any.whl"));

        Assert.Equal(HttpStatusCode.BadGateway, download.StatusCode);
    }

    [Fact]
    public async Task Upstream_failures_are_502_never_an_allow()
    {
        await Problem(await Developer().GetAsync(Path("/pypi/simple/flaky/")), HttpStatusCode.BadGateway, "gateway.upstream-unavailable");
    }

    [Fact]
    public async Task Pip_signs_in_with_a_personal_token_as_a_password()
    {
        var created = await Developer().PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "laptop pip", days = 30 });
        var token = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        var client = fixture.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"__token__:{token}")));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/pypi/simple/six/"))).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("__token__:flock_not-a-real-token")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Path("/pypi/simple/six/"))).StatusCode);
    }
}
