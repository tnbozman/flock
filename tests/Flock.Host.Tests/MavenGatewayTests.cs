using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 9's demo through the real host, against recorded Maven Central. A developer asks for what a JVM
/// build downloaded; intake hashes every file of each version itself and checks it against Central's
/// checksums and Gradle's module; a team lead approves; mvn and Gradle then see only the approved versions,
/// and each file is verified against the sha256 flock recorded for it. Unapproved versions are absent and
/// their files denied with a reason; upstream errors are 502, never an allow.
/// </summary>
public sealed class MavenGatewayTests : IAsyncLifetime
{
    private const string Inventory = """
        ./org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.pom
        ./org/slf4j/slf4j-parent/2.0.9/slf4j-parent-2.0.9.pom
        ./org/jspecify/jspecify/1.0.0/jspecify-1.0.0.pom
        """;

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

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private static object Request(string lockfile) =>
        new { ecosystem = "maven", project = "billing-api", justification = "Logging for the billing service", lockfile };

    private async Task<JsonElement> ApprovedAsync(string lockfile = Inventory)
    {
        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Request(lockfile)), HttpStatusCode.Created);
        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();
        await Json(await Lead().PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "slf4j and jspecify: widely used, no build plugins." }), HttpStatusCode.OK);
        return submitted;
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public async Task What_a_maven_build_downloaded_is_requested_hashed_file_by_file_and_approved()
    {
        var submitted = await ApprovedAsync();

        var items = submitted.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("name").GetString()!);
        Assert.Equal(["org.jspecify/jspecify", "org.slf4j/slf4j-api", "org.slf4j/slf4j-parent"], items.Keys.Order(StringComparer.Ordinal));
        var slf4j = items["org.slf4j/slf4j-api"];
        Assert.Equal("pkg:maven/org.slf4j/slf4j-api@2.0.9", slf4j.GetProperty("purl").GetString());
        Assert.StartsWith("sha256-", slf4j.GetProperty("integrity").GetString(), StringComparison.Ordinal);
        Assert.Contains($"slf4j-api-2.0.9.jar sha256:{RecordedUpstream.MavenSha256("org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar")}", slf4j.GetProperty("files").GetString(), StringComparison.Ordinal);

        // The vet check asked OSV about it by Maven's own name, and found the (synthetic) moderate advisory.
        var advisory = slf4j.GetProperty("evidence").GetProperty("advisories")[0];
        Assert.Equal("GHSA-f1ck-mvn0-0006", advisory.GetProperty("id").GetString());

        var status = await Json(await Dev().GetAsync(Path("/api/v1/status?purl=pkg:maven/org.slf4j/slf4j-api@2.0.9")), HttpStatusCode.OK);
        Assert.Equal("Approved", status.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Mvn_sees_only_approved_versions_and_downloads_each_file_verified()
    {
        await ApprovedAsync();
        var client = Dev();

        var metadata = await client.GetAsync(Path("/maven/org/slf4j/slf4j-api/maven-metadata.xml"));
        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        var xml = XDocument.Parse(await metadata.Content.ReadAsStringAsync());
        Assert.Equal(["2.0.9"], xml.Descendants("version").Select(v => v.Value));

        var jar = await client.GetAsync(Path("/maven/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar"));
        Assert.Equal(HttpStatusCode.OK, jar.StatusCode);
        Assert.Equal(RecordedUpstream.MavenSha256("org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar"), Sha256(await jar.Content.ReadAsByteArrayAsync()));

        var pomSha1 = await client.GetStringAsync(Path("/maven/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.pom.sha1"));
        Assert.Equal(File.ReadAllText(RecordedUpstream.Fixture("maven", "org", "slf4j", "slf4j-api", "2.0.9", "slf4j-api-2.0.9.pom.sha1")).Trim(), pomSha1);

        // The parent pom is a version of one file, and Gradle reads the module that lists jspecify's files.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/maven/org/slf4j/slf4j-parent/2.0.9/slf4j-parent-2.0.9.pom"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/maven/org/jspecify/jspecify/1.0.0/jspecify-1.0.0.module"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/maven/org/jspecify/jspecify/1.0.0/jspecify-1.0.0-sources.jar"))).StatusCode);
    }

    [Fact]
    public async Task An_unapproved_version_is_absent_and_its_files_denied_with_a_reason()
    {
        await ApprovedAsync();

        var metadata = await Dev().GetStringAsync(Path("/maven/org/slf4j/slf4j-api/maven-metadata.xml"));
        Assert.DoesNotContain("2.0.16", metadata, StringComparison.Ordinal);

        var denied = await Json(await Dev().GetAsync(Path("/maven/org/slf4j/slf4j-api/2.0.16/slf4j-api-2.0.16.jar")), HttpStatusCode.Forbidden);
        Assert.Equal("gateway.not-approved", denied.GetProperty("code").GetString());
        Assert.Contains("org.slf4j/slf4j-api@2.0.16 isn't in the flock", denied.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_host.Maven.Requests, r => r.Contains("2.0.16", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_not_approved_with_its_version_is_denied()
    {
        await ApprovedAsync();

        // slf4j-api 2.0.9 has no Gradle module, so only its pom and jar were hashed and approved.
        var denied = await Json(await Dev().GetAsync(Path("/maven/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9-sources.jar")), HttpStatusCode.Forbidden);
        Assert.Contains("isn't one of the files approved", denied.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_artifact_with_nothing_approved_is_not_in_the_flock()
    {
        var refused = await Json(await Dev().GetAsync(Path("/maven/org/slf4j/slf4j-api/maven-metadata.xml")), HttpStatusCode.NotFound);

        Assert.Equal("gateway.not-in-flock", refused.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Bytes_changed_upstream_after_approval_are_never_served()
    {
        await ApprovedAsync();
        _host.Maven.Bytes("/maven2/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar", Encoding.UTF8.GetBytes("swapped after approval"));

        var refused = await Json(await Dev().GetAsync(Path("/maven/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar")), HttpStatusCode.BadGateway);

        Assert.Equal("gateway.integrity-mismatch", refused.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_approved_version_deleted_upstream_is_a_lost_sheep()
    {
        await ApprovedAsync();
        _host.Maven.Status("/maven2/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.pom", HttpStatusCode.NotFound);
        _host.Maven.Route("/maven2/org/slf4j/slf4j-api/maven-metadata.xml", () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<metadata><groupId>org.slf4j</groupId><artifactId>slf4j-api</artifactId><versioning><versions><version>2.0.16</version></versions></versioning></metadata>"),
        });

        var metadata = await Dev().GetStringAsync(Path("/maven/org/slf4j/slf4j-api/maven-metadata.xml"));

        Assert.DoesNotContain("2.0.9", metadata, StringComparison.Ordinal);
        var status = await Json(await Dev().GetAsync(Path("/api/v1/status?purl=pkg:maven/org.slf4j/slf4j-api@2.0.9")), HttpStatusCode.OK);
        Assert.Equal("MissingUpstream", status.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Upstream_failures_are_502_never_an_allow()
    {
        await ApprovedAsync();
        _host.Maven.Status("/maven2/org/slf4j/slf4j-api/maven-metadata.xml", HttpStatusCode.ServiceUnavailable);
        _host.Maven.Throws("/maven2/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar");

        Assert.Equal(HttpStatusCode.BadGateway, (await Dev().GetAsync(Path("/maven/org/slf4j/slf4j-api/maven-metadata.xml"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, (await Dev().GetAsync(Path("/maven/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar"))).StatusCode);
    }

    [Fact]
    public async Task A_request_fails_whole_when_upstream_checksums_disagree_with_its_bytes()
    {
        _host.Maven.Bytes("/maven2/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar", Encoding.UTF8.GetBytes("not what Central published"));

        var response = await Dev().PostAsJsonAsync(Path("/api/v1/requests"), Request(Inventory));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("sha1", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mvn_and_gradle_sign_in_with_a_personal_token_after_a_basic_challenge()
    {
        await ApprovedAsync();
        var anonymous = await _host.CreateClient().GetAsync(Path("/maven/org/slf4j/slf4j-api/maven-metadata.xml"));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Basic", Assert.Single(anonymous.Headers.WwwAuthenticate).Scheme);

        var created = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "laptop mvn", days = 30 }), HttpStatusCode.Created);
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"dev:{created.GetProperty("token").GetString()}")));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/maven/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.pom"))).StatusCode);
    }

    [Fact]
    public async Task A_snapshot_or_a_signature_is_not_something_flock_serves()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Dev().GetAsync(Path("/maven/com/example/app/1.0-SNAPSHOT/app-1.0-SNAPSHOT.jar"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Dev().GetAsync(Path("/maven/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar.asc"))).StatusCode);
    }
}
