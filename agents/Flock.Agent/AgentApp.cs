using Flock.Agent.Mcp;
using Flock.Agent.Models;
using Flock.Agent.Observability;
using Flock.Agent.Runs;
using Flock.Agent.Skills;
using Flock.Agent.Webhooks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Flock.Agent;

/// <summary>Composes the agent: options, skills, models, flock over MCP, the webhook endpoint and the run worker.</summary>
public static class AgentApp
{
    public static WebApplicationBuilder AddFlockAgent(this WebApplicationBuilder builder)
    {
        builder.AddAgentObservability();
        builder.Services.AddAgentCore(builder.Configuration);
        builder.Services.AddSingleton<IValidateOptions<AgentOptions>, AgentOptionsValidator>();
        builder.Services.AddOptions<AgentOptions>().ValidateOnStart();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<WebhookVerifier>();
        builder.Services.AddSingleton<EventQueue>();
        builder.Services.AddHostedService<RunWorker>();
        builder.Services.AddHttpClient(McpFlockConnector.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(1));
        builder.Services.AddSingleton<IFlockConnector, McpFlockConnector>();
        builder.Services.AddProblemDetails();
        builder.Services.AddHealthChecks().AddCheck<SkillsHealthCheck>("skills", tags: ["ready"]);
        return builder;
    }

    /// <summary>What both the service and the eval command need: options, skills, models and the runner.</summary>
    public static IServiceCollection AddAgentCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AgentOptions>().Bind(configuration.GetSection(AgentOptions.Section));
        services.AddSingleton<ISkillCatalog, SkillCatalog>();
        services.AddSingleton<IChatClientFactory, ChatClientFactory>();
        services.AddScoped<ISkillRunner, SkillRunner>();
        return services;
    }

    public static WebApplication MapFlockAgent(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.MapAgentEvents();
        app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new() { Predicate = c => c.Tags.Contains("ready") });
        return app;
    }
}

/// <summary>Ready when the skills load and at least one is woken by an event.</summary>
internal sealed class SkillsHealthCheck(ISkillCatalog skills) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var loaded = await skills.LoadAsync(cancellationToken);
        return loaded.Any(s => s.Events.Count > 0)
            ? HealthCheckResult.Healthy($"{loaded.Count} skills")
            : HealthCheckResult.Unhealthy("No skill is woken by any event.");
    }
}
