using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 15's demo, kept as a regression test: flock opens up to agents. An assistant (an MCP client here) checks an
/// unapproved package, reads why, and asks for it; a team lead approves in flock; the install then works. The same
/// agent token is refused on approve, and a note sent twice is stored once.
/// </summary>
public sealed class AgentDemoTests : IAsyncLifetime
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

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.developer"));

    private HttpClient Shepherd() => _host.CreateClient(TestTokens.Keycloak("shepherd", "flock.team-lead"));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static string Lockfile => File.ReadAllText(RecordedUpstream.Fixture("npm", "package-lock.json"));

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private async Task<string> AgentTokenAsync(HttpClient maker, params string[] scopes) =>
        (await Json(await maker.PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "assistant", days = 7, agent = true, scopes }), HttpStatusCode.Created))
            .GetProperty("token").GetString()!;

    private HttpClient WithToken(string token)
    {
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<McpClient> McpAsync(string token)
    {
        var http = WithToken(token);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: CancellationToken.None);
    }

    private static JsonElement Result(CallToolResult result)
    {
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(result.IsError != true, text);
        return JsonElement.Parse(text);
    }

    [Fact]
    public async Task An_assistant_checks_explains_and_asks_a_person_approves_and_the_install_works()
    {
        var token = await AgentTokenAsync(Dev(), "request", "note");
        await using var mcp = await McpAsync(token);

        // The assistant checks left-pad 1.3.0: nobody has asked for it yet, so it can't be installed.
        var before = Result(await mcp.CallToolAsync("check_package", new Dictionary<string, object?> { ["purl"] = "pkg:npm/left-pad@1.3.0" }));
        Assert.Equal("Unknown", before.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await WithToken(token).GetAsync(Path("/npm/left-pad"))).StatusCode);

        // It asks for the project's lockfile, on the developer's behalf, through the same path as the REST API.
        var requested = Result(await mcp.CallToolAsync("request_packages", new Dictionary<string, object?>
        {
            ["ecosystem"] = "npm",
            ["project"] = "billing-web",
            ["justification"] = "Padding invoice numbers",
            ["lockfile"] = Lockfile,
        }));
        var id = requested.GetProperty("summary").GetProperty("id").GetGuid();
        Assert.Equal("Pending", requested.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal("Keycloak dev (agent: assistant)", requested.GetProperty("summary").GetProperty("requestedByName").GetString());

        // It explains, in a note on the request, and sends the note twice: it's stored once.
        var note = new Dictionary<string, object?>
        {
            ["text"] = "left-pad is tiny, has no install scripts and the same publisher as before.",
            ["requestId"] = id,
            ["evidence"] = new[] { "install-scripts" },
            ["idempotencyKey"] = "evt-1",
        };
        var first = Result(await mcp.CallToolAsync("add_note", note));
        var again = Result(await mcp.CallToolAsync("add_note", note));
        Assert.Equal(first.GetProperty("note").GetProperty("id").GetGuid(), again.GetProperty("note").GetProperty("id").GetGuid());
        Assert.True(first.GetProperty("created").GetBoolean());
        Assert.False(again.GetProperty("created").GetBoolean());
        var notes = await Json(await Shepherd().GetAsync(Path($"/api/v1/notes?request={id}")), HttpStatusCode.OK);
        var shown = Assert.Single(notes.EnumerateArray());
        Assert.True(shown.GetProperty("agent").GetBoolean());
        Assert.Equal("assistant", shown.GetProperty("agentName").GetString());
        Assert.Equal("Keycloak dev", shown.GetProperty("authorName").GetString());

        // The agent token can't approve, through REST or MCP: there is no tool for it.
        Assert.Equal(HttpStatusCode.Forbidden, (await WithToken(token).PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "agent says yes" })).StatusCode);
        Assert.DoesNotContain(await mcp.ListToolsAsync(), t => t.Name.StartsWith("approve", StringComparison.Ordinal) || t.Name.StartsWith("assess", StringComparison.Ordinal) || t.Name.StartsWith("reject", StringComparison.Ordinal));

        // A team lead decides, in flock.
        await Json(await Shepherd().PostAsJsonAsync(Path($"/api/v1/review/{id}/approve"), new { reason = "Tiny and stable" }), HttpStatusCode.OK);

        // The install now works, verified against the approved hash, and the assistant sees it approved.
        var tarball = await WithToken(token).GetAsync(Path("/npm/left-pad/-/left-pad-1.3.0.tgz"));
        Assert.Equal(HttpStatusCode.OK, tarball.StatusCode);
        Assert.Equal(RecordedUpstream.LeftPad130Integrity, RecordedUpstream.Sha512(await tarball.Content.ReadAsByteArrayAsync()));
        var after = Result(await mcp.CallToolAsync("check_package", new Dictionary<string, object?> { ["purl"] = "pkg:npm/left-pad@1.3.0" }));
        Assert.Equal("Approved", after.GetProperty("state").GetString());

        // The audit trail tells the agent's note apart from the person's decision.
        var audit = await Json(await _host.CreateClient(TestTokens.Keycloak("auditor", "flock.cyber-lead")).GetAsync(Path("/api/v1/insights/audit")), HttpStatusCode.OK);
        var lines = audit.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("summary").GetString()!).ToList();
        Assert.Contains(lines, l => l.StartsWith("Agent assistant, for Keycloak dev, added a note", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("Keycloak shepherd approved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_read_only_agent_sees_only_the_read_tools_and_cannot_call_the_others()
    {
        await using var mcp = await McpAsync(await AgentTokenAsync(Dev()));

        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["check_package", "compare_versions", "find_usage", "get_advisories", "get_approved_versions", "get_assessments", "get_fix_path", "get_notes", "get_request"], tools);

        var refused = await CallOrErrorAsync(mcp, "request_packages", new() { ["ecosystem"] = "npm", ["project"] = "x", ["justification"] = "y", ["lockfile"] = Lockfile });
        Assert.True(refused, "request_packages ran for a token without the request scope");
        Assert.True(await CallOrErrorAsync(mcp, "add_note", new() { ["text"] = "hello", ["purl"] = "pkg:npm/left-pad@1.3.0" }), "add_note ran for a token without the note scope");
        Assert.Empty((await Json(await Dev().GetAsync(Path("/api/v1/requests")), HttpStatusCode.OK)).EnumerateArray());
    }

    [Fact]
    public async Task The_read_tools_answer_like_the_REST_API()
    {
        await _host.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
        await using var mcp = await McpAsync(await AgentTokenAsync(Dev()));

        var versions = Result(await mcp.CallToolAsync("get_approved_versions", new Dictionary<string, object?> { ["ecosystem"] = "npm", ["name"] = "left-pad" }));
        Assert.Equal("1.3.0", Assert.Single(versions.EnumerateArray()).GetProperty("version").GetString());

        var advisories = Result(await mcp.CallToolAsync("get_advisories", new Dictionary<string, object?> { ["purl"] = "pkg:npm/left-pad@1.3.0" }));
        Assert.Equal("left-pad", advisories.GetProperty("name").GetString());

        var bad = await mcp.CallToolAsync("check_package", new Dictionary<string, object?> { ["purl"] = "left-pad" });
        Assert.True(bad.IsError);
        Assert.Contains("pkg:<type>/<name>@<version>", Assert.IsType<TextContentBlock>(Assert.Single(bad.Content)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_token_the_MCP_server_points_to_its_protected_resource_metadata()
    {
        var anonymous = _host.CreateClient();

        var response = await anonymous.PostAsJsonAsync(Path("/mcp"), new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\"", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);

        var metadata = await Json(await anonymous.GetAsync(Path("/.well-known/oauth-protected-resource/mcp")), HttpStatusCode.OK);
        Assert.Equal("http://localhost/mcp", metadata.GetProperty("resource").GetString());
        Assert.Contains(TestTokens.KeycloakIssuer, metadata.GetProperty("authorization_servers").EnumerateArray().Select(s => s.GetString()));
    }

    [Fact]
    public async Task A_person_signed_in_uses_the_same_tools_under_their_roles()
    {
        var token = TestTokens.Keycloak("dev", "flock.developer");
        await using var mcp = await McpAsync(token);

        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Contains("request_packages", tools);
        Assert.Contains("add_note", tools);
    }

    /// <summary>True when the server refused the call, as a protocol error or an error result.</summary>
    private static async Task<bool> CallOrErrorAsync(McpClient mcp, string tool, Dictionary<string, object?> arguments)
    {
        try
        {
            return (await mcp.CallToolAsync(tool, arguments)).IsError == true;
        }
        catch (McpException)
        {
            return true;
        }
    }
}
