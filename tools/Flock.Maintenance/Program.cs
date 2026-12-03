using System.Text.Json;
using Flock.Maintenance;

// flock's maintenance tool (docs/maintenance.md).
//   live   [--ecosystem <name>] [--drill <name>] [--out <report.json>] [--no-drift]
//          Takes every provider's canary through its real code against the live registries, and compares
//          their answers with the recorded fixtures. Exit 1 when any contract check fails.
//   issues --live <report.json|-> --installs <result> --run-url <url> [--out <plan.json>]
//          Turns a nightly run into the issues to open, comment on and close.
//   drills Lists the simulated upstream breaks.
var options = Options.Parse(args.Skip(1));
switch (args.FirstOrDefault())
{
    case "live":
        {
            var drill = options.Get("drill") is { Length: > 0 } name ? Drills.Find(name) : null;
            var checks = await new UpstreamChecks().RunAsync(Canaries.Only(options.Get("ecosystem")), drill, CancellationToken.None);
            IReadOnlyList<DriftResult> drift = [];
            if (!options.Has("no-drift") && drill is null)
            {
                using var handler = new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
                drift = await new UpstreamDrift(handler, Options.Fixtures()).RunAsync(CancellationToken.None);
            }

            var report = new LiveReport(drill?.Name, checks, drift);
            if (options.Get("out") is { } output)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report, LiveReport.Json));
            }

            Console.WriteLine(report.ToMarkdown());
            return report.Passed ? 0 : 1;
        }

    case "issues":
        {
            var path = options.Get("live");
            LiveReport? live = path is not null && File.Exists(path)
                ? JsonSerializer.Deserialize<LiveReport>(await File.ReadAllTextAsync(path), LiveReport.Json)
                : null;
            var plan = NightlyIssues.Plan(live, options.Get("installs") ?? "skipped", new Uri(options.Get("run-url") ?? "https://github.com/"));
            var json = JsonSerializer.Serialize(plan, LiveReport.Json);
            if (options.Get("out") is { } output)
            {
                await File.WriteAllTextAsync(output, json);
            }
            else
            {
                Console.WriteLine(json);
            }

            return 0;
        }

    case "drills":
        foreach (var drill in Drills.All)
        {
            Console.WriteLine($"{drill.Name,-24} {drill.Ecosystem ?? "all",-6} {drill.Description}");
        }

        return 0;

    default:
        Console.Error.WriteLine("usage: Flock.Maintenance live|issues|drills [options] (see docs/maintenance.md)");
        return 2;
}

internal sealed class Options
{
    private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);

    public static Options Parse(IEnumerable<string> args)
    {
        var options = new Options();
        string? pending = null;
        foreach (var arg in args)
        {
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                pending = arg[2..];
                options._values[pending] = null;
            }
            else if (pending is not null)
            {
                options._values[pending] = arg;
                pending = null;
            }
        }

        return options;
    }

    public string? Get(string name) => _values.GetValueOrDefault(name);

    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>The repository's <c>tests/fixtures</c>, found from the working directory up.</summary>
    public static string Fixtures()
    {
        var dir = new DirectoryInfo(Environment.CurrentDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Flock.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Run from inside the flock repository."), "tests", "fixtures");
    }
}
