using Flock.Cli;

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
return await Cli.RunAsync(args, new ProcessEnvironment(), http, Console.Out, Console.Error, CancellationToken.None);
