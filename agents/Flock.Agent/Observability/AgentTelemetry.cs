using System.Diagnostics;
using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Flock.Agent.Observability;

/// <summary>
/// The agent's traces and metrics: one span per skill run (event, skill, model, tools called, outcome), with Agent
/// Framework's and Microsoft.Extensions.AI's own gen_ai spans (tokens used, duration) under it.
/// </summary>
public static class AgentTelemetry
{
    public const string SourceName = "Flock.Agent";
    public static readonly ActivitySource Source = new(SourceName);
    private static readonly Meter Meter = new(SourceName);

    /// <summary>Skill runs, by skill and outcome.</summary>
    public static readonly Counter<long> Runs = Meter.CreateCounter<long>("flock.agent.runs", description: "Skill runs, by skill and outcome");

    /// <summary>Events refused before anything read them, by reason.</summary>
    public static readonly Counter<long> Refused = Meter.CreateCounter<long>("flock.agent.events.refused", description: "Webhook deliveries refused, by reason");

    /// <summary>Structured JSON logs to stdout, as flock writes them, and OTLP export when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set.</summary>
    public static WebApplicationBuilder AddAgentObservability(this WebApplicationBuilder builder)
    {
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(o =>
        {
            o.IncludeScopes = true;
            o.UseUtcTimestamp = true;
            o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
        });

        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("flock-agent", serviceVersion: typeof(AgentTelemetry).Assembly.GetName().Version?.ToString()))
            .WithTracing(t => t.AddSource(SourceName, "Microsoft.Agents.AI*", "Experimental.Microsoft.Extensions.AI*").AddAspNetCoreInstrumentation().AddHttpClientInstrumentation())
            .WithMetrics(m => m.AddMeter(SourceName, "Microsoft.Agents.AI*", "Experimental.Microsoft.Extensions.AI*").AddAspNetCoreInstrumentation().AddHttpClientInstrumentation());
        builder.Logging.AddOpenTelemetry(o =>
        {
            o.IncludeScopes = true;
            o.IncludeFormattedMessage = true;
        });

        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            otel.UseOtlpExporter();
        }

        return builder;
    }
}
