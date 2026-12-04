using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Agent;
using Flock.Agent.Evals;
using Flock.Agent.Models;
using Flock.Agent.Skills;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Flock.Agent.Tests;

/// <summary>
/// A model that follows a script instead of thinking: each turn, the script sees the conversation so far and the
/// tools offered, and answers. No test calls a real model.
/// </summary>
public sealed class ScriptedModel(Func<ScriptedModel.Turn, ChatResponse> script) : IChatClient
{
    public sealed record Turn(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)
    {
        public IReadOnlyList<string> ToolNames => Options?.Tools?.Select(t => t.Name).ToList() ?? [];

        public IEnumerable<FunctionResultContent> Results => Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>();

        public string User => string.Join("\n", Messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text));
    }

    public List<Turn> Turns { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var turn = new Turn([.. messages], options);
        Turns.Add(turn);
        return Task.FromResult(script(turn));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    public static ChatResponse Say(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    public static ChatResponse Call(string tool, Dictionary<string, object?> arguments, string id = "call-1") =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(id, tool, arguments)]));

    /// <summary>A script that makes the calls in order, one per turn, then answers.</summary>
    public static ScriptedModel Calls(string answer, params (string Tool, Dictionary<string, object?> Arguments)[] calls) =>
        new(turn =>
        {
            var made = turn.Results.Count();
            return made < calls.Length ? Call(calls[made].Tool, calls[made].Arguments, $"call-{made}") : Say(answer);
        });
}

/// <summary>Hands out scripted models by name, as the real factory hands out configured ones.</summary>
public sealed class ScriptedModels(params (string Name, IChatClient Model)[] models) : IChatClientFactory
{
    public List<string> Used { get; } = [];

    public bool Has(string model) => models.Any(m => m.Name == model);

    public IChatClient Create(string model)
    {
        Used.Add(model);
        return models.Single(m => m.Name == model).Model;
    }
}

public static class Agent
{
    public static string Source => Path.Combine(AppContext.BaseDirectory, "skills");

    public static string Evals => Path.Combine(AppContext.BaseDirectory, "evals");

    public static IReadOnlyList<RecordedTool> Tools { get; } = RecordedFlock.LoadTools(Path.Combine(Evals, "tools.json"));

    public static AgentOptions Options(string? custom = null, params string[] disabled)
    {
        var options = new AgentOptions
        {
            WebhookSecret = Webhook.Secret,
            Flock = new FlockConnectionOptions { McpUrl = new Uri("http://flock.test/mcp"), Token = "flock_test" },
            Skills = new SkillFolderOptions { Base = Source, Custom = custom, Disabled = [.. disabled] },
            DefaultModel = "default",
            RunTimeout = TimeSpan.FromSeconds(30),
        };
        options.Models["default"] = new ModelOptions { Provider = "anthropic", Model = "claude-sonnet-5-5", ApiKey = "test" };
        options.Models["local"] = new ModelOptions { Provider = "openai-compatible", Model = "qwen3:14b", Endpoint = new Uri("http://ollama.test/v1") };
        return options;
    }

    public static SkillCatalog Catalog(AgentOptions? options = null) => new(Microsoft.Extensions.Options.Options.Create(options ?? Options()), NullLoggerFactory.Instance);

    public static RecordedFlock Flock(Dictionary<string, JsonNode?>? answers = null) => new(Tools, answers ?? []);
}

public static class Webhook
{
    public const string Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";

    public static string RequestId { get; } = "7d1f0c9e-3b6a-4c55-9a51-0f1e2d3c4b5a";

    public static JsonObject Event(string kind, string subject, string? title = null, string id = "a1b2c3d4e5f60718293a4b5c6d7e8f90") => new()
    {
        ["specversion"] = "1.0",
        ["id"] = id,
        ["source"] = "/flock/notifications",
        ["type"] = $"flock.notifications.{kind}.v1",
        ["time"] = "2026-12-04T09:00:00Z",
        ["subject"] = subject,
        ["datacontenttype"] = "application/json",
        ["data"] = new JsonObject { ["kind"] = kind, ["title"] = title ?? $"{kind} about {subject}", ["body"] = "", ["link"] = "https://flock.test/", ["audience"] = "role:flock.team-lead" },
    };

    public static Webhooks.FlockEvent Parse(JsonObject cloudEvent)
    {
        Assert.True(Webhooks.FlockEvent.TryParse(System.Text.Encoding.UTF8.GetBytes(cloudEvent.ToJsonString()), out var parsed, out var error), error);
        return parsed!;
    }

    public static JsonNode Json(string text) => JsonNode.Parse(text)!;

    public static JsonSerializerOptions Web { get; } = new(JsonSerializerDefaults.Web);
}
