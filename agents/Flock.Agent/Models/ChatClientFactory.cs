using System.ClientModel;
using Anthropic;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;

namespace Flock.Agent.Models;

/// <summary>Makes the chat client for a configured model. Tests put a scripted one in its place: no test calls a real model.</summary>
public interface IChatClientFactory
{
    /// <summary>Whether <paramref name="model"/> names a configured model.</summary>
    bool Has(string model);

    /// <summary>A chat client for the configured model named <paramref name="model"/>.</summary>
    IChatClient Create(string model);
}

/// <summary>
/// OpenAI and OpenAI-compatible endpoints (a local Ollama or vLLM, or Azure OpenAI's v1 API) through the OpenAI
/// SDK, Anthropic through its own SDK; each as a <see cref="IChatClient"/>, which any Agent Framework agent runs on.
/// </summary>
public sealed class ChatClientFactory(IOptions<AgentOptions> options) : IChatClientFactory
{
    public const string OpenAI = "openai";
    public const string OpenAICompatible = "openai-compatible";
    public const string Anthropic = "anthropic";

    public static readonly IReadOnlySet<string> Providers = new HashSet<string>([OpenAI, OpenAICompatible, Anthropic], StringComparer.OrdinalIgnoreCase);

    public bool Has(string model) => options.Value.Models.ContainsKey(model);

    public IChatClient Create(string model)
    {
        if (!options.Value.Models.TryGetValue(model, out var settings))
        {
            throw new InvalidOperationException($"No model named '{model}' is configured under Agent:Models.");
        }

        return settings.Provider.ToLowerInvariant() switch
        {
            Anthropic => new AnthropicClient { ApiKey = settings.ApiKey ?? "", BaseUrl = settings.Endpoint?.ToString() ?? "https://api.anthropic.com" }
                .AsIChatClient(settings.Model, settings.MaxOutputTokens),
            OpenAI or OpenAICompatible => new OpenAIClient(
                    new ApiKeyCredential(string.IsNullOrEmpty(settings.ApiKey) ? "none" : settings.ApiKey),
                    new OpenAIClientOptions { Endpoint = settings.Endpoint })
                .GetChatClient(settings.Model)
                .AsIChatClient(),
            _ => throw new InvalidOperationException($"Agent:Models:{model}:Provider '{settings.Provider}' isn't one the agent knows."),
        };
    }
}
