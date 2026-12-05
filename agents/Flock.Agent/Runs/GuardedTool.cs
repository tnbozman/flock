using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Flock.Agent.Runs;

/// <summary>What one run's tools saw: which were called, and the first passage that addressed an AI.</summary>
public sealed class ToolGuard
{
    private readonly List<string> called = [];

    public IReadOnlyList<string> Called
    {
        get
        {
            lock (called)
            {
                return [.. called];
            }
        }
    }

    public string? Suspicious { get; private set; }

    internal void Saw(string tool, string? result)
    {
        lock (called)
        {
            called.Add(tool);
            Suspicious ??= InjectionDetector.Find(result);
        }
    }
}

/// <summary>A flock tool as the model gets it: the same call, with its answer checked for text aimed at an AI.</summary>
public sealed class GuardedTool(AIFunction inner, ToolGuard guard) : DelegatingAIFunction(inner)
{
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var result = await base.InvokeCoreAsync(arguments, cancellationToken);
        guard.Saw(Name, result switch
        {
            null => null,
            string text => text,
            JsonElement json => json.GetRawText(),
            _ => JsonSerializer.Serialize(result, AIJsonUtilities.DefaultOptions),
        });
        return result;
    }
}
