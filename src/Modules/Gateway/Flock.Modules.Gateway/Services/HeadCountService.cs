using System.Collections.Concurrent;
using System.Text.Json;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SdkApprovedVersion = Flock.Providers.Sdk.ApprovedVersion;

namespace Flock.Modules.Gateway.Services;

/// <summary>Settings under <c>Gateway:HeadCount</c>.</summary>
public sealed class HeadCountOptions
{
    public const string Section = "Gateway:HeadCount";

    /// <summary>Whether the nightly head count runs. Anyone allowed can still start one by hand.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The time of day (UTC) the nightly head count starts.</summary>
    public TimeSpan At { get; set; } = TimeSpan.FromHours(2);

    /// <summary>
    /// When more than this share of the flock seems gone at once, upstream is more likely broken
    /// (or misconfigured) than the packages deleted, so nothing is marked lost and the count halts.
    /// </summary>
    public double MaxLostShare { get; set; } = 0.25;

    /// <summary>Packages asked about at once.</summary>
    public int Concurrency { get; set; } = 4;
}

/// <summary>What one head count found.</summary>
/// <param name="StartedAt">When it started.</param>
/// <param name="FinishedAt">When it finished.</param>
/// <param name="By">Who started it: <c>the nightly head count</c>, or a person's name.</param>
/// <param name="Checked">Approved versions looked for.</param>
/// <param name="Lost">Package URLs of versions gone upstream, now leaving the flock.</param>
/// <param name="Changed">Package URLs of versions whose upstream hash changed: hidden by the gate.</param>
/// <param name="Unreachable">Packages upstream couldn't answer for. Nothing about them changed.</param>
/// <param name="Halted">Why nothing was marked lost, when the count stopped itself.</param>
public sealed record HeadCountResult(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string By,
    int Checked,
    IReadOnlyList<string> Lost,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> Unreachable,
    string? Halted)
{
    /// <summary>Package URLs of approved versions upstream deprecates: still served, but flagged where they ship.</summary>
    public IReadOnlyList<string> Deprecated { get; init; } = [];
}

/// <summary>
/// The head count: looks for every approved version upstream, through the same provider code the
/// gate serves with. A version upstream no longer has is a lost sheep and leaves the flock. flock
/// keeps no copies, so this is how a deleted or yanked package leaves the supply chain even when
/// nobody installs it.
/// </summary>
public interface IHeadCountService
{
    Task<HeadCountResult> CountAsync(string by, CancellationToken cancellationToken);

    /// <summary>
    /// The last head count, by whichever replica ran it, or null when there hasn't been one. The
    /// Catalogue keeps it, since the Gateway keeps no data of its own.
    /// </summary>
    Task<HeadCountResult?> LastAsync(CancellationToken cancellationToken);
}

internal sealed partial class HeadCountService(
    IEnumerable<IEcosystemProvider> providers,
    ISender sender,
    IEventPublisher events,
    IOptions<HeadCountOptions> options,
    TimeProvider clock,
    ILogger<HeadCountService> logger) : IHeadCountService
{
    public const string Nightly = "the nightly head count";

    /// <summary>The job's name, for its lease and its result.</summary>
    public const string Job = "gateway.head-count";

    private static readonly JsonSerializerOptions ResultJson = new(JsonSerializerDefaults.Web);

    public async Task<HeadCountResult?> LastAsync(CancellationToken cancellationToken) =>
        await sender.SendAsync(new GetJobResult(Job), cancellationToken) is { } json
            ? JsonSerializer.Deserialize<HeadCountResult>(json, ResultJson)
            : null;

    public async Task<HeadCountResult> CountAsync(string by, CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        var flock = await sender.SendAsync(new ListApprovedPackages(null), cancellationToken);
        var lost = new ConcurrentBag<(string Ecosystem, string Name, string Version)>();
        var changed = new ConcurrentBag<(string Purl, string Expected)>();
        var unreachable = new ConcurrentBag<string>();
        var answered = new ConcurrentBag<CheckedPackage>();
        var deprecated = new ConcurrentBag<DeprecatedVersion>();
        var checkedCount = 0;

        // The Catalogue is asked one package at a time (its data layer isn't shared across threads);
        // only the upstream calls run side by side.
        var packages = new List<(string Ecosystem, string Name, IEcosystemProvider? Provider, IReadOnlyList<SdkApprovedVersion> Approved)>();
        foreach (var package in flock.GroupBy(p => (p.Ecosystem, p.Name)))
        {
            var (ecosystem, name) = package.Key;
            var approved = await ApprovedAsync(ecosystem, name, cancellationToken);
            checkedCount += approved.Count;
            packages.Add((ecosystem, name, providers.FirstOrDefault(p => string.Equals(p.Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase)), approved));
        }

        await Parallel.ForEachAsync(
            packages.Where(p => p.Provider is not null && p.Approved.Count > 0),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Value.Concurrency), CancellationToken = cancellationToken },
            async (package, token) =>
            {
                var (ecosystem, name, provider, approved) = package;
                try
                {
                    var context = new GatewayContext(new Uri($"https://flock.invalid/{provider!.Ecosystem}/"));
                    var metadata = await provider.GetMetadataAsync(new MetadataRequest(name), approved, context, token);
                    foreach (var version in metadata.MissingUpstream)
                    {
                        lost.Add((ecosystem, name, version));
                    }

                    answered.Add(new CheckedPackage(ecosystem, name));
                    foreach (var (version, message) in metadata.Deprecated)
                    {
                        deprecated.Add(new DeprecatedVersion(new PackageKey(ecosystem, name, version), message));
                    }

                    foreach (var version in metadata.IntegrityMismatches)
                    {
                        changed.Add((GatewayService.Purl(ecosystem, name, version), approved.First(a => a.Version == version).Integrity.ToString()));
                    }
                }
                catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.NotFound)
                {
                    foreach (var version in approved)
                    {
                        lost.Add((ecosystem, name, version.Version));
                    }
                }
                catch (UpstreamException ex)
                {
                    LogUnreachable(logger, ex, ecosystem, name, ex.Failure);
                    unreachable.Add(GatewayService.Purl(ecosystem, name, null));
                }
            });

        string? halted = null;
        if (lost.Count > 3 && lost.Count > checkedCount * options.Value.MaxLostShare)
        {
            halted = $"{lost.Count} of {checkedCount} versions seem gone upstream at once, more than Gateway:HeadCount:MaxLostShare allows. "
                + "Upstream is more likely broken than the packages deleted, so none were marked lost. Check the upstream settings and count again.";
            LogHalted(logger, lost.Count, checkedCount);
        }
        else
        {
            foreach (var (ecosystem, name, version) in lost.OrderBy(l => l.Name, StringComparer.Ordinal).ThenBy(l => l.Version, StringComparer.Ordinal))
            {
                await events.PublishAsync(GatewayService.EventSource, new UpstreamMissing(GatewayService.Purl(ecosystem, name, version)) { NoticedBy = Nightly == by ? Nightly : $"a head count by {by}" }, cancellationToken);
            }
        }

        foreach (var (purl, expected) in changed.OrderBy(c => c.Purl, StringComparer.Ordinal))
        {
            await events.PublishAsync(GatewayService.EventSource, new IntegrityMismatch(purl, expected, "head-count"), cancellationToken);
        }

        await sender.SendAsync(new RecordDeprecations([.. answered], [.. deprecated]), cancellationToken);
        var result = new HeadCountResult(
            started,
            clock.GetUtcNow(),
            by,
            checkedCount,
            [.. lost.Select(l => GatewayService.Purl(l.Ecosystem, l.Name, l.Version)).Order(StringComparer.Ordinal)],
            [.. changed.Select(c => c.Purl).Order(StringComparer.Ordinal)],
            [.. unreachable.Order(StringComparer.Ordinal)],
            halted)
        {
            Deprecated = [.. deprecated.Select(d => GatewayService.Purl(d.Package.Ecosystem, d.Package.Name, d.Package.Version)).Order(StringComparer.Ordinal)],
        };
        await sender.SendAsync(new SaveJobResult(Job, JsonSerializer.Serialize(result, ResultJson)), cancellationToken);
        LogCounted(logger, result.Checked, result.Lost.Count, result.Changed.Count, result.Unreachable.Count, by);
        await events.PublishAsync(GatewayService.EventSource, new FlockCounted(result.Checked, halted is null ? result.Lost.Count : 0, result.Changed.Count, result.Unreachable.Count, by), cancellationToken);
        return result;
    }

    private async Task<IReadOnlyList<SdkApprovedVersion>> ApprovedAsync(string ecosystem, string name, CancellationToken cancellationToken) =>
        [.. (await sender.SendAsync(new GetApprovedVersions(ecosystem, name), cancellationToken))
            .Select(v => Integrity.TryParse(v.Integrity, out var integrity) ? new SdkApprovedVersion(v.Version, integrity) { Files = v.Files } : null)
            .OfType<SdkApprovedVersion>()];

    [LoggerMessage(EventId = 3010, Level = LogLevel.Information, Message = "Head count by {By}: {Checked} versions checked, {Lost} lost, {Changed} changed, {Unreachable} packages unreachable")]
    private static partial void LogCounted(ILogger logger, int @checked, int lost, int changed, int unreachable, string by);

    [LoggerMessage(EventId = 3011, Level = LogLevel.Warning, Message = "Head count couldn't reach upstream ({Failure}) for {Ecosystem} {Package}; left it as it was")]
    private static partial void LogUnreachable(ILogger logger, Exception exception, string ecosystem, string package, UpstreamFailure failure);

    [LoggerMessage(EventId = 3012, Level = LogLevel.Error, Message = "Head count halted: {Lost} of {Checked} versions seem gone upstream at once; none marked lost")]
    private static partial void LogHalted(ILogger logger, int lost, int @checked);
}
