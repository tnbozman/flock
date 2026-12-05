using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Flock.Agent;
using Flock.Agent.Mcp;
using Flock.Agent.Models;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 17's demo, kept as a regression test: a red request gets a draft risk assessment from the flock agent; the
/// cyber lead edits it and records it; the audit trail shows the agent's draft and the person's decision as separate
/// entries. The agent compares what changed inside the package through flock, which reads both tarballs in memory and
/// keeps nothing. flock and the agent run as separate hosts that talk only over HTTP, as in production.
/// </summary>
public sealed partial class AssessmentDraftDemoTests : IAsyncLifetime
{
    private const string Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";
    private const string LeftPad113 = "sha512-m3z9QHpSXmd2H8Z5jnSXbGONPty4dFQfH1QpGgivzrEzICgsi50j9S+aGc77EaLoHpbw0BzP5+k1pp2UajTRuw==";
    private const string LeftPad120 = "sha512-OQadpCyFCT/VLniZQgym8d3/ofIJtuZyw2ibsVeIUOexKgW/osn8+mMFJbwGMPeDC4GnLzD8q115WPCDx4YRWg==";
    private const string Red = "pkg:npm/left-pad@1.1.3";
    private readonly FlockHostFactory _flock = new();
    private string _token = "";
    private AgentHost? _agent;

    public async Task InitializeAsync()
    {
        _flock.Settings["Notifications:Webhooks:agent:Url"] = "http://agent.test/events";
        _flock.Settings["Notifications:Webhooks:agent:Format"] = "cloudevents";
        _flock.Settings["Notifications:Webhooks:agent:Kinds:0"] = "request-waiting";
        _flock.Settings["Notifications:Webhooks:agent:Secret"] = Secret;
        _flock.TestServices = services => services.Configure<HttpClientFactoryOptions>("flock-notifications-webhooks", o =>
            o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = new Forward(() => _agent!.Server.CreateHandler())));
        _ = _flock.Server;
        await _flock.RecordAsync("npm", "left-pad", "1.2.0", PackageState.Approved, LeftPad120);

        var made = await Dev().PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "flock-agent", days = 7, agent = true, scopes = new[] { "note" } });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        _token = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        _agent = new AgentHost(_flock, _token);
        _ = _agent.Server;
    }

    public Task DisposeAsync()
    {
        _agent?.Dispose();
        _flock.Dispose();
        return Task.CompletedTask;
    }

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private HttpClient Dev() => _flock.CreateClient(TestTokens.Keycloak("dev", "flock.developer"));

    private HttpClient Cyber() => _flock.CreateClient(TestTokens.Keycloak("cyber", "flock.reader", "flock.cyber-lead"));

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private static string Lockfile(string version, string integrity) =>
        "{\"lockfileVersion\":3,\"packages\":{\"\":{\"dependencies\":{\"left-pad\":\"" + version + "\"}}," +
        "\"node_modules/left-pad\":{\"version\":\"" + version + "\",\"resolved\":\"https://registry.npmjs.org/left-pad/-/left-pad-" + version + ".tgz\"," +
        "\"integrity\":\"" + integrity + "\"}}}";

    private async Task<T> EventuallyAsync<T>(Func<Task<T?>> probe, string what)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(60); DateTime.UtcNow < deadline; await Task.Delay(250))
        {
            if (await probe() is { } found)
            {
                return found;
            }
        }

        Assert.Fail($"{what} didn't appear within a minute.");
        return default!;
    }

    [Fact]
    public async Task A_red_request_gets_a_draft_the_cyber_lead_edits_and_records_and_the_audit_trail_keeps_them_apart()
    {
        var submitted = await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"),
            new { ecosystem = "npm", project = "billing-web", justification = "Padding invoice numbers", lockfile = Lockfile("1.1.3", LeftPad113) }), HttpStatusCode.Created);
        Assert.Equal("Red", submitted.GetProperty("summary").GetProperty("tier").GetString());
        var id = submitted.GetProperty("summary").GetProperty("id").GetGuid();

        // The agent's draft lands on the red version; its note on the request points there.
        var draft = await EventuallyAsync(async () =>
        {
            var notes = await Cyber().GetFromJsonAsync<JsonElement>(Path($"/api/v1/notes?purl={Uri.EscapeDataString(Red)}"));
            return notes.EnumerateArray().FirstOrDefault(n => n.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.Object) is { ValueKind: JsonValueKind.Object } found ? (JsonElement?)found : null;
        }, "The agent's draft") ?? default;
        Assert.True(draft.GetProperty("agent").GetBoolean());
        Assert.Equal(["GHSA-f1ck-kev0-0001"], draft.GetProperty("draft").GetProperty("advisoryIds").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(30, draft.GetProperty("draft").GetProperty("days").GetInt32());
        var summary = await EventuallyAsync(async () =>
            (await Cyber().GetFromJsonAsync<JsonElement>(Path($"/api/v1/notes?request={id}"))).EnumerateArray().Select(n => (JsonElement?)n).FirstOrDefault(), "The agent's note on the request") ?? default;
        Assert.Contains($"A draft assessment for {Red} is on that version", summary.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Contains(_agent!.Model.Called, c => c == "compare_versions");

        // The draft decided nothing: the request still waits, and the agent's own token can't record an assessment.
        Assert.Equal("Pending", (await Json(await Dev().GetAsync(Path($"/api/v1/requests/{id}")), HttpStatusCode.OK)).GetProperty("summary").GetProperty("status").GetString());
        var agent = _flock.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync(Path("/api/v1/assessments"), new { purl = Red, rationale = draft.GetProperty("draft").GetProperty("rationale").GetString(), days = 30 })).StatusCode);

        // The cyber lead starts from the draft, shortens it, and records it as theirs.
        var recorded = await Json(await Cyber().PostAsJsonAsync(Path("/api/v1/assessments"), new
        {
            purl = Red,
            advisoryIds = new[] { "GHSA-f1ck-kev0-0001" },
            rationale = draft.GetProperty("draft").GetProperty("rationale").GetString() + " Checked the two call sites myself.",
            days = 14,
            draftNoteId = draft.GetProperty("id").GetGuid(),
        }), HttpStatusCode.Created);
        Assert.Equal("Keycloak cyber", recorded.GetProperty("assessedBy").GetString());
        Assert.Equal("Keycloak dev (agent: flock-agent)", recorded.GetProperty("draftedBy").GetString());
        Assert.False(recorded.GetProperty("asDrafted").GetBoolean());
        Assert.Equal("Approved", (await Json(await Dev().GetAsync(Path($"/api/v1/requests/{id}")), HttpStatusCode.OK)).GetProperty("summary").GetProperty("status").GetString());

        // Two entries: the agent's draft, and the person's decision.
        var trail = await EventuallyAsync(async () =>
        {
            var entries = (await Cyber().GetFromJsonAsync<JsonElement>(Path($"/api/v1/insights/audit?subject={Uri.EscapeDataString(Red)}"))).GetProperty("entries").EnumerateArray().ToList();
            return entries.Any(e => e.GetProperty("type").GetString() == "flock.advisories.risk-accepted.v1") && entries.Any(e => e.GetProperty("type").GetString() == "flock.agents.note-added.v1") ? entries : null;
        }, "The audit trail");
        var drafted = trail.Single(e => e.GetProperty("type").GetString() == "flock.agents.note-added.v1");
        Assert.Equal("agent flock-agent for Keycloak dev", drafted.GetProperty("actor").GetString());
        Assert.Contains("added a draft risk assessment (a cyber lead decides)", drafted.GetProperty("summary").GetString(), StringComparison.Ordinal);
        var decided = trail.Single(e => e.GetProperty("type").GetString() == "flock.advisories.risk-accepted.v1");
        Assert.Equal("Keycloak cyber", decided.GetProperty("actor").GetString());
        Assert.EndsWith("starting from Keycloak dev (agent: flock-agent)'s draft, which they changed.", decided.GetProperty("summary").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_changed_inside_a_package_is_compared_over_REST_and_MCP_and_no_file_text_comes_back()
    {
        var compared = await Json(await Dev().GetAsync(Path("/api/v1/compare?purl=pkg:npm/left-pad@1.3.0&from=1.2.0")), HttpStatusCode.OK);

        Assert.Equal("pkg:npm/left-pad@1.2.0", compared.GetProperty("from").GetProperty("purl").GetString());
        Assert.True(compared.GetProperty("from").GetProperty("approved").GetBoolean());
        Assert.False(compared.GetProperty("to").GetProperty("approved").GetBoolean());
        Assert.Equal(RecordedUpstream.LeftPad130Integrity, compared.GetProperty("to").GetProperty("integrity").GetString());
        var changed = compared.GetProperty("changed").EnumerateArray().Select(c => c.GetProperty("path").GetString()).ToList();
        Assert.Contains("index.d.ts", changed);
        Assert.Contains("package.json", changed);
        Assert.DoesNotContain("module.exports", compared.GetRawText(), StringComparison.Ordinal);

        // Without a version to compare with, the release before it upstream; nothing earlier means nothing to compare.
        var previous = await Json(await Dev().GetAsync(Path("/api/v1/compare?purl=pkg:npm/left-pad@1.3.0")), HttpStatusCode.OK);
        Assert.Equal("pkg:npm/left-pad@1.2.0", previous.GetProperty("from").GetProperty("purl").GetString());
        var missing = await Json(await Dev().GetAsync(Path("/api/v1/compare?purl=pkg:npm/left-pad@1.3.0&from=0.0.1")), HttpStatusCode.BadRequest);
        Assert.EndsWith("#gateway.not-comparable", missing.GetProperty("type").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _flock.CreateClient().GetAsync(Path("/api/v1/compare?purl=pkg:npm/left-pad@1.3.0"))).StatusCode);

        var http = _flock.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp }, http, NullLoggerFactory.Instance, ownsHttpClient: true));
        var tool = await mcp.CallToolAsync("compare_versions", new Dictionary<string, object?> { ["purl"] = "pkg:npm/left-pad@1.3.0", ["fromVersion"] = "1.2.0" });
        Assert.NotEqual(true, tool.IsError);
        var text = string.Concat(tool.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));
        Assert.Contains("\"changedCount\"", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The model, recorded: it reads the request, compares the red version with the approved one, then answers with a
    /// note and a draft for the red version. A request with no red version gets NO NOTE.
    /// </summary>
    private sealed partial class RecordedModel : IChatClient
    {
        public List<string> Called { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var conversation = messages.ToList();
            var results = conversation.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToList();
            if (results.Count == 0)
            {
                Called.Add("get_request");
                var id = RequestId().Match(string.Join("\n", conversation.Select(m => m.Text))).Groups[1].Value;
                return Call("get_request", new() { ["id"] = id });
            }

            var request = results[0].Result?.ToString() ?? "";
            if (!request.Contains("Red", StringComparison.Ordinal))
            {
                return Say("NO NOTE");
            }

            if (results.Count == 1)
            {
                Called.Add("compare_versions");
                return Call("compare_versions", new() { ["purl"] = Red, ["fromVersion"] = "1.2.0" });
            }

            var advisory = Advisory().Match(request).Value;
            return Say($"""
                billing-web's request has 1 red version, left-pad 1.1.3 ({advisory}, known exploited); 1.2.0 is already in the flock.
                Check whether anything passes untrusted input to leftPad.
                Evidence: {advisory}
                DRAFT {Red}
                Advisories: {advisory}
                Days: 30
                Rationale: leftPad is only called on invoice numbers we generate; no untrusted input reaches it. 1.2.0 is approved, so the project can move within a month.
                END DRAFT
                """);
        }

        private static Task<ChatResponse> Call(string tool, Dictionary<string, object?> arguments) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"c-{tool}", tool, arguments)])));

        private static Task<ChatResponse> Say(string text) => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        [GeneratedRegex("Request id: ([0-9a-f-]{36})")]
        private static partial Regex RequestId();

        [GeneratedRegex("GHSA-[a-z0-9]{4}-[a-z0-9]{4}-[a-z0-9]{4}")]
        private static partial Regex Advisory();
    }

    private sealed class RecordedModels(RecordedModel model) : IChatClientFactory
    {
        public bool Has(string name) => name == "default";

        public IChatClient Create(string name) => model;
    }

    /// <summary>The flock agent with only its drafting skill on, pointed at the test flock and the recorded model.</summary>
    private sealed class AgentHost(FlockHostFactory flock, string token) : WebApplicationFactory<AgentOptions>
    {
        public RecordedModel Model { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Agent:WebhookSecret", Secret);
            builder.UseSetting("Agent:Flock:McpUrl", "http://localhost/mcp");
            builder.UseSetting("Agent:Flock:Token", token);
            builder.UseSetting("Agent:Models:default:Provider", "anthropic");
            builder.UseSetting("Agent:Models:default:Model", "recorded");
            builder.UseSetting("Agent:Skills:Disabled:0", "review-summary");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IChatClientFactory>(new RecordedModels(Model));
                services.Configure<HttpClientFactoryOptions>(McpFlockConnector.HttpClientName, o =>
                    o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = flock.Server.CreateHandler()));
            });
        }
    }

    private sealed class Forward(Func<HttpMessageHandler> target) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            InnerHandler ??= target();
            return base.SendAsync(request, cancellationToken);
        }
    }
}
