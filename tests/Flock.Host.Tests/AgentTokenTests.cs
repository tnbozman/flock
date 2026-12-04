using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 15: agent tokens. An assistant or the flock agent signs in with one and can read, and, if its maker ticked
/// them, ask for packages and add notes. It never decides: every decision endpoint refuses it, whoever made it.
/// </summary>
public sealed class AgentTokenTests : IAsyncLifetime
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

    private HttpClient Person(string subject, params string[] roles) => _host.CreateClient(TestTokens.Keycloak(subject, roles));

    private HttpClient WithToken(string token)
    {
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private static async Task<string> AgentTokenAsync(HttpClient maker, params string[] scopes)
    {
        var created = await Json(await maker.PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "flock agent", days = 30, agent = true, scopes }), HttpStatusCode.Created);
        return created.GetProperty("token").GetString()!;
    }

    public static TheoryData<string, string> Makers() => new()
    {
        { "lead", "flock.team-lead" },
        { "cyber", "flock.cyber-lead" },
    };

    [Theory]
    [MemberData(nameof(Makers))]
    public async Task An_agent_token_is_refused_on_every_decision_whoever_made_it(string subject, string role)
    {
        var maker = Person(subject, role, "flock.developer");
        var agent = WithToken(await AgentTokenAsync(maker, "request", "note"));
        var id = Guid.NewGuid();

        var decisions = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Get, "/api/v1/review/queue"),
            (HttpMethod.Post, $"/api/v1/review/{id}/approve"),
            (HttpMethod.Post, $"/api/v1/review/{id}/reject"),
            (HttpMethod.Post, "/api/v1/assessments"),
            (HttpMethod.Post, "/api/v1/advisories/scan"),
            (HttpMethod.Post, "/api/v1/head-count"),
            (HttpMethod.Get, "/api/v1/settings/review"),
            (HttpMethod.Put, "/api/v1/settings/review"),
            (HttpMethod.Get, "/api/v1/insights/audit"),
            (HttpMethod.Post, "/api/v1/insights/replay"),
            (HttpMethod.Get, "/api/v1/evidence"),
            (HttpMethod.Post, "/api/v1/evidence/risk-profile"),
            (HttpMethod.Post, "/api/v1/groups"),
            (HttpMethod.Get, "/api/v1/provisioning/tokens"),
            (HttpMethod.Post, "/api/v1/tokens"),
        };
        foreach (var (method, path) in decisions)
        {
            var response = await agent.SendAsync(new HttpRequestMessage(method, Path(path)) { Content = JsonContent.Create(new { reason = "agent says yes" }) });
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path} answered {response.StatusCode} to an agent token");
        }
    }

    [Fact]
    public async Task An_agent_token_reads_and_installs_but_holds_no_role()
    {
        var agent = WithToken(await AgentTokenAsync(Person("dev", "flock.developer")));

        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync(Path("/api/v1/status?purl=pkg:npm/left-pad@1.3.0"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync(Path("/npm/left-pad/-/left-pad-1.3.0.tgz"))).StatusCode);
        var me = await Json(await agent.GetAsync(Path("/api/v1/me")), HttpStatusCode.OK);
        Assert.Empty(me.GetProperty("roles").EnumerateArray());
        Assert.Contains("(agent: flock agent)", me.GetProperty("displayName").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_request_scope_an_agent_token_cannot_ask_for_packages()
    {
        var agent = WithToken(await AgentTokenAsync(Person("dev", "flock.developer")));

        var response = await agent.PostAsJsonAsync(Path("/api/v1/requests"), new { ecosystem = "npm", project = "x", justification = "y", lockfile = "{}" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Nobody_gives_an_agent_more_than_they_can_do_themselves()
    {
        var admin = Person("keeper", "flock.admin");

        var request = await admin.PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "bot", days = 30, agent = true, scopes = new[] { "request" } });
        var approve = await Person("dev", "flock.developer").PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "bot", days = 30, agent = true, scopes = new[] { "approve" } });

        Assert.EndsWith("#identity.agent-scope-not-held", (await Json(request, HttpStatusCode.Forbidden)).GetProperty("type").GetString(), StringComparison.Ordinal);
        Assert.EndsWith("#identity.invalid-agent-scope", (await Json(approve, HttpStatusCode.BadRequest)).GetProperty("type").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_token_is_listed_with_its_scopes_and_can_be_revoked()
    {
        var dev = Person("dev", "flock.developer");
        var token = await AgentTokenAsync(dev, "request", "note");

        var listed = Assert.Single((await Json(await dev.GetAsync(Path("/api/v1/tokens")), HttpStatusCode.OK)).EnumerateArray());
        Assert.True(listed.GetProperty("agent").GetBoolean());
        Assert.Equal(["read", "request", "note"], listed.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await dev.DeleteAsync(Path($"/api/v1/tokens/{listed.GetProperty("id").GetString()}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithToken(token).GetAsync(Path("/api/v1/status?purl=pkg:npm/left-pad@1.3.0"))).StatusCode);
    }

    [Fact]
    public async Task A_personal_token_still_acts_as_a_reader()
    {
        var created = await Json(await Person("dev", "flock.developer").PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "laptop", days = 30 }), HttpStatusCode.Created);

        var me = await Json(await WithToken(created.GetProperty("token").GetString()!).GetAsync(Path("/api/v1/me")), HttpStatusCode.OK);

        Assert.False(created.TryGetProperty("scopes", out var scopes) && scopes.ValueKind != JsonValueKind.Null);
        Assert.Equal(["flock.reader"], me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }
}
