using Flock.Agent.Evals;

namespace Flock.Agent;

/// <summary>
/// The agent's entry point. A named class rather than top-level statements, so a test project can host flock and
/// the agent side by side without two <c>Program</c> types.
/// </summary>
internal static class AgentProgram
{
    /// <summary>
    /// <c>eval [folder]</c> runs the recorded eval set against the configured models and exits: run it before swapping
    /// a model. Anything else starts the service.
    /// </summary>
    public static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "eval")
        {
            return await EvalCommand.RunAsync(args[1..]);
        }

        var builder = WebApplication.CreateBuilder(args);
        builder.AddFlockAgent();
        var app = builder.Build();
        app.MapFlockAgent();
        await app.RunAsync();
        return 0;
    }
}
