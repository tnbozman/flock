using Microsoft.Extensions.Options;

namespace Flock.Agent.Evals;

/// <summary>
/// <c>Flock.Agent eval [folder]</c>: runs every recorded case (default: the <c>evals</c> folder shipped with the agent)
/// against the configured models and skills, prints each verdict, and exits non-zero if any case fails. It calls the
/// real model, so it costs tokens; it never touches flock.
/// </summary>
public static class EvalCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddAgentCore(builder.Configuration);
        builder.Services.AddSingleton<EvalRunner>();
        using var host = builder.Build();

        var folder = args.FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "evals");
        var options = host.Services.GetRequiredService<IOptions<AgentOptions>>().Value;
        var problems = AgentOptionsValidator.ValidateModels(options).ToList();
        if (problems.Count > 0)
        {
            await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, problems));
            return 2;
        }

        var tools = RecordedFlock.LoadTools(Path.Combine(folder, "tools.json"));
        var runner = host.Services.GetRequiredService<EvalRunner>();
        var failed = 0;
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Where(p => Path.GetFileName(p) != "tools.json").Order(StringComparer.Ordinal))
        {
            var result = await runner.RunAsync(EvalCase.Load(path), tools, CancellationToken.None);
            Console.WriteLine($"{(result.Passed ? "pass" : "FAIL")}  {result.Case}");
            foreach (var failure in result.Failures)
            {
                Console.WriteLine($"      {failure}");
            }

            failed += result.Passed ? 0 : 1;
        }

        Console.WriteLine(failed == 0 ? "Every case passed." : $"{failed} cases failed.");
        return failed == 0 ? 0 : 1;
    }
}
