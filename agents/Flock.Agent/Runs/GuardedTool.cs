using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Flock.Agent.Runs;

/// <summary>
/// What one run's tools saw: which were called, the first passage that addressed an AI, and the package versions
/// flock named (a draft may only be about a version flock showed the run, never one the model made up).
/// </summary>
public sealed partial class ToolGuard
{
    /// <summary>The finding flock's comparison gives a file in a package that addresses an AI.</summary>
    public const string ComparisonFlag = "\"text-addresses-ai\"";

    private readonly List<string> called = [];
    private readonly HashSet<string> purls = new(StringComparer.Ordinal);

    /// <summary>True when a tool's answer named <paramref name="purl"/>.</summary>
    public bool Named(string purl)
    {
        lock (called)
        {
            return purls.Contains(purl);
        }
    }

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
            if (result is not null)
            {
                if (result.Contains(ComparisonFlag, StringComparison.Ordinal))
                {
                    Suspicious ??= "flock's comparison found a file in the package that addresses an AI (text-addresses-ai)";
                }

                foreach (Match match in PurlPattern().Matches(result))
                {
                    purls.Add(match.Value);
                }
            }
        }
    }

    [GeneratedRegex(@"pkg:[a-z]+/[^\s""',@\\]+@[^\s""',)\\]+", RegexOptions.None, matchTimeoutMilliseconds: 250)]
    private static partial Regex PurlPattern();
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
