using System.Globalization;
using System.Net;
using System.Text;
using Flock.Agent.Runs;
using Flock.Agent.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Flock.Agent.Tests;

/// <summary>The agent's one door: <c>POST /events</c>, which takes only what flock signed.</summary>
public sealed class EventEndpointTests : IDisposable
{
    private readonly AgentFactory _agent = new();

    public void Dispose() => _agent.Dispose();

    private static StringContent Signed(string body, string id = "evt-1", DateTimeOffset? at = null, string secret = Webhook.Secret)
    {
        var timestamp = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var content = new StringContent(body, Encoding.UTF8, "application/cloudevents+json");
        content.Headers.Add(WebhookVerifier.IdHeader, id);
        content.Headers.Add(WebhookVerifier.TimestampHeader, timestamp);
        content.Headers.Add(WebhookVerifier.SignatureHeader, "v1," + Convert.ToBase64String(WebhookVerifier.Sign(secret, id, timestamp, Encoding.UTF8.GetBytes(body))));
        return content;
    }

    private static string Waiting(string id = "evt-1") => Webhook.Event("request-waiting", Webhook.RequestId, id: id).ToJsonString();

    [Fact]
    public async Task A_signed_event_is_accepted_at_once_and_handed_to_its_skills()
    {
        var response = await _agent.CreateClient().PostAsync(new Uri("/events", UriKind.Relative), Signed(Waiting()));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var handled = await _agent.Runner.Next.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(("request-waiting", Guid.Parse(Webhook.RequestId)), (handled.Kind, handled.RequestId!.Value));
    }

    [Fact]
    public async Task An_unsigned_event_is_refused_and_nothing_runs()
    {
        var response = await _agent.CreateClient().PostAsync(new Uri("/events", UriKind.Relative), new StringContent(Waiting(), Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(_agent.Runner.Next.Task.IsCompleted);
    }

    [Fact]
    public async Task An_event_signed_with_another_secret_is_refused() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await _agent.CreateClient().PostAsync(new Uri("/events", UriKind.Relative), Signed(Waiting(), secret: "whsec_" + Convert.ToBase64String(new byte[32])))).StatusCode);

    [Fact]
    public async Task A_replayed_old_event_is_refused() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await _agent.CreateClient().PostAsync(new Uri("/events", UriKind.Relative), Signed(Waiting(), at: DateTimeOffset.UtcNow.AddMinutes(-10)))).StatusCode);

    [Fact]
    public async Task A_signed_body_that_isnt_a_flock_event_is_a_bad_request() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await _agent.CreateClient().PostAsync(new Uri("/events", UriKind.Relative), Signed("{\"hello\":1}"))).StatusCode);

    [Fact]
    public async Task A_retried_delivery_runs_once()
    {
        var client = _agent.CreateClient();
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync(new Uri("/events", UriKind.Relative), Signed(Waiting("evt-twice"), "evt-twice"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(new Uri("/events", UriKind.Relative), Signed(Waiting("evt-twice"), "evt-twice"))).StatusCode);
    }

    [Fact]
    public async Task A_red_request_waiting_for_team_leads_and_cyber_leads_runs_once()
    {
        // flock raises request-waiting twice for a red request, with two event ids: one look is enough.
        var client = _agent.CreateClient();
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync(new Uri("/events", UriKind.Relative), Signed(Waiting("evt-leads"), "evt-leads"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(new Uri("/events", UriKind.Relative), Signed(Waiting("evt-cyber"), "evt-cyber"))).StatusCode);
    }

    [Fact]
    public async Task A_huge_body_is_refused_before_it_is_read() =>
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await _agent.CreateClient().PostAsync(new Uri("/events", UriKind.Relative), Signed(new string('x', EventEndpoints.MaxBody + 1)))).StatusCode);

    [Fact]
    public async Task It_is_ready_when_its_skills_load()
    {
        Assert.Equal(HttpStatusCode.OK, (await _agent.CreateClient().GetAsync(new Uri("/health/ready", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _agent.CreateClient().GetAsync(new Uri("/health/live", UriKind.Relative))).StatusCode);
    }

    [Theory]
    [InlineData("Agent:WebhookSecret", "Agent:WebhookSecret is required")]
    [InlineData("Agent:Flock:McpUrl", "Agent:Flock:McpUrl is required")]
    [InlineData("Agent:Flock:Token", "Agent:Flock:Token or Agent:Flock:TokenFile is required")]
    [InlineData("Agent:Models:default:Provider", "Provider must be one of")]
    public async Task It_refuses_to_start_without_what_it_needs_to_work_safely(string missing, string message)
    {
        // Built directly rather than through WebApplicationFactory: when a minimal-hosting app fails to start, the
        // factory can race the app's own shutdown and report ObjectDisposedException instead of the real reason.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(AgentFactory.Settings.Where(s => s.Key != missing).Select(s => KeyValuePair.Create(s.Key, (string?)s.Value)));
        builder.AddFlockAgent();
        await using var app = builder.Build();

        var error = await Assert.ThrowsAnyAsync<OptionsValidationException>(() => app.StartAsync());
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    private sealed class RecordingRunner : ISkillRunner
    {
        public TaskCompletionSource<FlockEvent> Next { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<SkillRun>> HandleAsync(FlockEvent flockEvent, CancellationToken cancellationToken)
        {
            Next.TrySetResult(flockEvent);
            return Task.FromResult<IReadOnlyList<SkillRun>>([]);
        }
    }

    private sealed class AgentFactory : WebApplicationFactory<AgentOptions>
    {
        public RecordingRunner Runner { get; } = new();

        public static Dictionary<string, string> Settings => new()
        {
            ["Agent:WebhookSecret"] = Webhook.Secret,
            ["Agent:Flock:McpUrl"] = "http://flock.test/mcp",
            ["Agent:Flock:Token"] = "flock_test",
            ["Agent:Skills:Base"] = Agent.Source,
            ["Agent:Models:default:Provider"] = "anthropic",
            ["Agent:Models:default:Model"] = "claude-sonnet-5-5",
        };

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            foreach (var (key, value) in Settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services => services.AddSingleton<ISkillRunner>(Runner));
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            return base.CreateHost(builder);
        }
    }
}
