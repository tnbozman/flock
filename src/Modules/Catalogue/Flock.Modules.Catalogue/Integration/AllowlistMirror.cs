using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Catalogue.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Catalogue.Integration;

/// <summary>Settings under <c>Catalogue:Mirror</c>. With no <see cref="Kind"/>, there is no mirror.</summary>
public sealed class MirrorOptions
{
    public const string Section = "Catalogue:Mirror";

    /// <summary><c>github</c> commits through the GitHub API; <c>directory</c> writes files to <see cref="Path"/>.</summary>
    public string? Kind { get; set; }

    /// <summary>GitHub: <c>owner/name</c>, such as <c>tnbozman/flock-allowlist</c>.</summary>
    public string? Repository { get; set; }

    public string Branch { get; set; } = "main";

    /// <summary>GitHub: a token that can write contents to <see cref="Repository"/> and nothing else.</summary>
    public string? Token { get; set; }

    /// <summary>GitHub: the API's address, for GitHub Enterprise Server.</summary>
    public Uri ApiUrl { get; set; } = new("https://api.github.com/");

    /// <summary>Directory: where the files go.</summary>
    public string? Path { get; set; }

    /// <summary>How long to gather changes before writing them as one commit.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>Where the mirror's files go.</summary>
public interface IMirrorTarget
{
    /// <summary>Writes the files as one change. Unchanged files make no change at all.</summary>
    Task WriteAsync(IReadOnlyList<MirrorFile> files, string message, CancellationToken cancellationToken);
}

/// <summary>Packages waiting to be mirrored. A null entry asks for everything.</summary>
public sealed class MirrorQueue
{
    private readonly Channel<(string Ecosystem, string Name)?> _channel = Channel.CreateUnbounded<(string, string)?>();

    public void Enqueue(string ecosystem, string name) => _channel.Writer.TryWrite((ecosystem, name));

    public void EnqueueEverything() => _channel.Writer.TryWrite(null);

    public ChannelReader<(string Ecosystem, string Name)?> Reader => _channel.Reader;
}

/// <summary>Queues the packages a decision changed for the mirror. Never holds up the decision.</summary>
internal sealed class MirrorOnChange(MirrorQueue queue) : IIntegrationEventHandler<PackageVersionsChanged>
{
    public Task HandleAsync(CloudEvent<PackageVersionsChanged> envelope, CancellationToken cancellationToken)
    {
        foreach (var name in envelope.Data.Names)
        {
            queue.Enqueue(envelope.Data.Ecosystem, name);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Keeps the read-only allowlist mirror in step with the fold: everything once at start-up, then
/// each package a decision changes, gathered into one commit. The mirror is for audit only; if it
/// fails, flock logs it, tries again and carries on deciding.
/// </summary>
internal sealed partial class AllowlistMirrorWorker(
    MirrorQueue queue,
    IServiceScopeFactory scopes,
    IOptions<MirrorOptions> options,
    ILogger<AllowlistMirrorWorker> logger) : BackgroundService
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        queue.EnqueueEverything();
        var failures = 0;
        while (await queue.Reader.WaitToReadAsync(stoppingToken))
        {
            await Task.Delay(options.Value.Delay, stoppingToken);
            var everything = false;
            var packages = new HashSet<(string, string)>();
            while (queue.Reader.TryRead(out var item))
            {
                if (item is { } package)
                {
                    packages.Add(package);
                }
                else
                {
                    everything = true;
                }
            }

            try
            {
                await SyncAsync(everything ? null : packages, stoppingToken);
                failures = 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                var wait = Backoff[Math.Min(failures++, Backoff.Length - 1)];
                LogFailed(logger, ex, wait);

                // Try again later with everything: the mirror is derived, so a full sync always heals it.
                _ = Task.Delay(wait, stoppingToken).ContinueWith(_ => queue.EnqueueEverything(), TaskScheduler.Default);
            }
        }
    }

    internal async Task SyncAsync(IReadOnlyCollection<(string Ecosystem, string Name)>? packages, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IPackageVersionRepository>();
        packages ??= await repository.ListPackagesAsync(cancellationToken);
        if (packages.Count == 0)
        {
            return;
        }

        var files = new List<MirrorFile>();
        foreach (var (ecosystem, name) in packages)
        {
            var versions = await repository.ListVersionsAsync(ecosystem, name, cancellationToken);
            if (versions.Count > 0)
            {
                files.Add(AllowlistWriter.Render(ecosystem, name, versions));
            }
        }

        var message = files.Count == 1 ? $"flock: update {files[0].Path}" : $"flock: update {files.Count} packages";
        var target = scope.ServiceProvider.GetRequiredService<IMirrorTarget>();
        await target.WriteAsync(files, message, cancellationToken);
        LogSynced(logger, files.Count);
    }

    [LoggerMessage(EventId = 2101, Level = LogLevel.Information, Message = "Allowlist mirror is up to date for {Count} packages")]
    private static partial void LogSynced(ILogger logger, int count);

    [LoggerMessage(EventId = 2102, Level = LogLevel.Error, Message = "Allowlist mirror couldn't be written; trying again in {Wait}")]
    private static partial void LogFailed(ILogger logger, Exception exception, TimeSpan wait);
}

/// <summary>Writes the mirror's files to a folder, for a volume someone else pushes, or for tests.</summary>
internal sealed class DirectoryMirrorTarget(IOptions<MirrorOptions> options) : IMirrorTarget
{
    public async Task WriteAsync(IReadOnlyList<MirrorFile> files, string message, CancellationToken cancellationToken)
    {
        var root = System.IO.Path.GetFullPath(options.Value.Path ?? throw new InvalidOperationException("Catalogue:Mirror:Path is not set."));
        foreach (var file in files)
        {
            var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, file.Path));
            if (!path.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{file.Path} would be written outside the mirror.");
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, file.Content, cancellationToken);
        }
    }
}

/// <summary>
/// Commits the mirror's files to a GitHub repository with the Git Data API, so the host needs no
/// git binary (its image has none). A commit is only made when a file actually changed, and only
/// as a fast-forward; if the branch moved, flock builds the commit again on top of it.
/// </summary>
internal sealed class GitHubMirrorTarget(HttpClient http, IOptions<MirrorOptions> options) : IMirrorTarget
{
    public const string HttpClientName = "flock-allowlist-mirror";
    private const int Attempts = 3;

    public async Task WriteAsync(IReadOnlyList<MirrorFile> files, string message, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            return;
        }

        var repo = $"repos/{options.Value.Repository}";
        var branch = Uri.EscapeDataString(options.Value.Branch);
        for (var attempt = 1; ; attempt++)
        {
            var head = await GetAsync<RefResponse>($"{repo}/git/ref/heads/{branch}", cancellationToken);
            var parent = await GetAsync<CommitResponse>($"{repo}/git/commits/{head.Object.Sha}", cancellationToken);
            var tree = await PostAsync<ShaResponse>($"{repo}/git/trees", new
            {
                base_tree = parent.Tree.Sha,
                tree = files.Select(f => new { path = f.Path, mode = "100644", type = "blob", content = f.Content }),
            }, cancellationToken);
            if (tree.Sha == parent.Tree.Sha)
            {
                return;
            }

            var commit = await PostAsync<ShaResponse>($"{repo}/git/commits", new { message, tree = tree.Sha, parents = new[] { head.Object.Sha } }, cancellationToken);
            using var update = await http.PatchAsJsonAsync(new Uri($"{repo}/git/refs/heads/{branch}", UriKind.Relative), new { sha = commit.Sha, force = false }, cancellationToken);
            if (update.IsSuccessStatusCode)
            {
                return;
            }

            if (update.StatusCode != HttpStatusCode.UnprocessableEntity || attempt == Attempts)
            {
                throw new HttpRequestException($"GitHub refused to move {options.Value.Branch} ({(int)update.StatusCode}).", null, update.StatusCode);
            }
        }
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub answered {(int)response.StatusCode} for {response.RequestMessage?.RequestUri?.AbsolutePath}.", null, response.StatusCode);
        }

        return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
            ?? throw new JsonException("GitHub's answer was empty.");
    }

    public static void Configure(IServiceProvider services, HttpClient client)
    {
        var mirror = services.GetRequiredService<IOptions<MirrorOptions>>().Value;
        client.BaseAddress = mirror.ApiUrl.AbsoluteUri.EndsWith('/') ? mirror.ApiUrl : new Uri(mirror.ApiUrl.AbsoluteUri + "/");
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("flock/1.0 (+https://github.com/tnbozman/flock)");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", mirror.Token);
    }

    private sealed record ShaResponse([property: JsonPropertyName("sha")] string Sha);

    private sealed record RefResponse([property: JsonPropertyName("object")] ShaResponse Object);

    private sealed record CommitResponse([property: JsonPropertyName("tree")] ShaResponse Tree);
}
