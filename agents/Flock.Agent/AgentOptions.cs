using Microsoft.Extensions.Options;

namespace Flock.Agent;

/// <summary>The agent's configuration, under <c>Agent</c>. See docs/flock-agent.md.</summary>
public sealed class AgentOptions
{
    public const string Section = "Agent";

    /// <summary>How to reach flock: its MCP server and the agent token to use there.</summary>
    public FlockConnectionOptions Flock { get; set; } = new();

    /// <summary>
    /// The webhook's secret, the same value as the <c>Secret</c> of the agent's webhook in flock
    /// (<c>whsec_</c> and base64). Events not signed with it are refused.
    /// </summary>
    public string WebhookSecret { get; set; } = "";

    /// <summary>Where skills come from.</summary>
    public SkillFolderOptions Skills { get; set; } = new();

    /// <summary>The models a skill may name, by name. <see cref="DefaultModel"/> must be one of them.</summary>
    public Dictionary<string, ModelOptions> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The model a skill runs on when it names none.</summary>
    public string DefaultModel { get; set; } = "default";

    /// <summary>How many rounds of tool calls a skill run may make before it must answer.</summary>
    public int MaxToolRounds { get; set; } = 8;

    /// <summary>How long one skill run may take. A run that takes longer writes no note.</summary>
    public TimeSpan RunTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How many events may wait for a run on one replica. Past it, flock is asked to retry later.</summary>
    public int QueueCapacity { get; set; } = 100;
}

public sealed class FlockConnectionOptions
{
    /// <summary>flock's MCP endpoint, such as <c>https://flock.example.com/mcp</c>.</summary>
    public Uri? McpUrl { get; set; }

    /// <summary>The agent token (<c>flock_...</c>), with the <c>read</c> and <c>note</c> scopes.</summary>
    public string? Token { get; set; }

    /// <summary>
    /// A file holding the token instead, such as a mounted Kubernetes secret. It is read for every run, so a
    /// rotated token is picked up without a restart.
    /// </summary>
    public string? TokenFile { get; set; }
}

public sealed class SkillFolderOptions
{
    /// <summary>The base skills shipped in the image. Relative paths are from the agent's own folder.</summary>
    public string Base { get; set; } = "skills";

    /// <summary>
    /// An organisation's own skills, usually a mounted volume (the image sets <c>/skills</c>). A skill here
    /// replaces the base skill of the same name; new names add skills. A missing folder means none.
    /// </summary>
    public string? Custom { get; set; }

    /// <summary>Skill names to switch off, base or custom.</summary>
    public List<string> Disabled { get; set; } = [];
}

public sealed class ModelOptions
{
    /// <summary><c>anthropic</c>, <c>openai</c>, or <c>openai-compatible</c> for a local model (Ollama, vLLM) or Azure OpenAI.</summary>
    public string Provider { get; set; } = "";

    /// <summary>The provider's model id, such as <c>claude-sonnet-5-5</c>, <c>gpt-5</c> or <c>qwen3:14b</c>.</summary>
    public string Model { get; set; } = "";

    /// <summary>The provider's API key. A local model may need none.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The endpoint, for <c>openai-compatible</c> (such as <c>http://ollama:11434/v1</c>) or a proxy.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>The most tokens a reply may use.</summary>
    public int MaxOutputTokens { get; set; } = 1024;
}

/// <summary>Refuses to start without what the agent needs to work safely: it fails closed, never open.</summary>
internal sealed class AgentOptionsValidator : IValidateOptions<AgentOptions>
{
    public ValidateOptionsResult Validate(string? name, AgentOptions options)
    {
        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.WebhookSecret))
        {
            failures.Add("Agent:WebhookSecret is required: the agent acts only on events signed by flock.");
        }

        if (options.Flock.McpUrl is null)
        {
            failures.Add("Agent:Flock:McpUrl is required, such as https://flock.example.com/mcp.");
        }

        if (string.IsNullOrWhiteSpace(options.Flock.Token) && string.IsNullOrWhiteSpace(options.Flock.TokenFile))
        {
            failures.Add("Agent:Flock:Token or Agent:Flock:TokenFile is required: an agent token with the read and note scopes.");
        }

        failures.AddRange(ValidateModels(options));
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    internal static IEnumerable<string> ValidateModels(AgentOptions options)
    {
        if (!options.Models.ContainsKey(options.DefaultModel))
        {
            yield return $"Agent:Models needs the default model '{options.DefaultModel}' (Agent:DefaultModel).";
        }

        foreach (var (name, model) in options.Models)
        {
            if (!Models.ChatClientFactory.Providers.Contains(model.Provider))
            {
                yield return $"Agent:Models:{name}:Provider must be one of {string.Join(", ", Models.ChatClientFactory.Providers)}.";
            }

            if (string.IsNullOrWhiteSpace(model.Model))
            {
                yield return $"Agent:Models:{name}:Model is required.";
            }

            if (string.Equals(model.Provider, Models.ChatClientFactory.OpenAICompatible, StringComparison.OrdinalIgnoreCase) && model.Endpoint is null)
            {
                yield return $"Agent:Models:{name}:Endpoint is required for an openai-compatible model.";
            }
        }
    }
}
