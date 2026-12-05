using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Gateway.Integration;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SdkApprovedVersion = Flock.Providers.Sdk.ApprovedVersion;

namespace Flock.Modules.Gateway.Services;

/// <summary>Compares what is inside two versions of a package. Evidence for people; it decides nothing.</summary>
public interface IComparisonService
{
    Task<Result<VersionComparison>> CompareAsync(CompareVersions request, CancellationToken cancellationToken);
}

/// <summary>Limits how many comparisons one replica runs at once: each holds two archives in memory.</summary>
internal sealed class ComparisonSlots(IOptions<CompareOptions> options) : IDisposable
{
    public SemaphoreSlim Slots { get; } = new(Math.Max(1, options.Value.MaxConcurrent));

    public void Dispose() => Slots.Dispose();
}

internal sealed partial class ComparisonService(
    IGatewayService gateway,
    ISender sender,
    ComparisonSlots slots,
    IOptions<CompareOptions> options,
    ILogger<ComparisonService> logger) : IComparisonService
{
    public const int MaxListed = 200;
    public const int MaxFindings = 100;

    /// <summary>Findings most worth a reviewer's time come first.</summary>
    private static readonly string[] Order =
    [
        ContentScanner.AddressesAi, "install-script-added", "install-script-changed", ContentScanner.SecretAccess, ContentScanner.EncodedPayload,
        ContentScanner.ProcessSpawn, ContentScanner.DynamicCode, ContentScanner.NetworkEndpoint, ContentScanner.NativeBinary, "native-binary-changed",
    ];

    public async Task<Result<VersionComparison>> CompareAsync(CompareVersions request, CancellationToken cancellationToken)
    {
        if (gateway.FindProvider(request.Ecosystem) is not { } provider)
        {
            return Errors.Unknown(request.Ecosystem);
        }

        var name = request.Name.Trim();
        var to = request.To.Trim();
        var from = request.From?.Trim();
        if (name.Length == 0 || to.Length == 0 || from is { Length: 0 })
        {
            return new Error(GatewayErrors.NotComparable, "Name the package and the version to compare.");
        }

        var settings = options.Value;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        var entered = false;
        try
        {
            await slots.Slots.WaitAsync(timeout.Token);
            entered = true;
            from ??= await PreviousAsync(provider, name, to, timeout.Token);
            if (from is null)
            {
                return new Error(GatewayErrors.NotComparable, $"{name} {to} is its first release upstream: there's nothing earlier to compare it with.");
            }

            if (string.Equals(from, to, StringComparison.Ordinal))
            {
                return new Error(GatewayErrors.NotComparable, "Compare two different versions.");
            }

            var approved = await ApprovedAsync(provider.Ecosystem, name, timeout.Token);
            var before = await ReadAsync(provider, name, from, approved, settings, timeout.Token);
            var after = await ReadAsync(provider, name, to, approved, settings, timeout.Token);
            var comparison = Compare(provider.Ecosystem, name, before, after);
            LogCompared(logger, comparison.From.Purl, comparison.To.Purl, comparison.AddedCount, comparison.RemovedCount, comparison.ChangedCount, comparison.Findings.Count);
            return comparison;
        }
        catch (ArchiveException ex)
        {
            LogNotCompared(logger, provider.Ecosystem, name, to, ex.Code);
            return new Error(ex.Code, ex.Message);
        }
        catch (UpstreamException ex)
        {
            LogNotCompared(logger, provider.Ecosystem, name, to, ex.Failure.ToString());
            return ex.Failure switch
            {
                UpstreamFailure.NotFound => new Error(GatewayErrors.NotComparable, ex.Message),
                UpstreamFailure.Mismatch => new Error(GatewayErrors.ArchiveMismatch, ex.Message),
                _ => new Error(GatewayErrors.UpstreamUnavailable, $"The upstream {provider.Ecosystem} registry didn't give a usable answer: {ex.Message}"),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogNotCompared(logger, provider.Ecosystem, name, to, "timeout");
            return new Error(GatewayErrors.UpstreamUnavailable, $"Comparing {name} took longer than {settings.Timeout.TotalSeconds:0} seconds; nothing was compared.");
        }
        finally
        {
            if (entered)
            {
                slots.Slots.Release();
            }
        }
    }

    private static async Task<string?> PreviousAsync(IEcosystemProvider provider, string name, string to, CancellationToken cancellationToken)
    {
        var facts = await provider.DescribeVersionsAsync(name, [to], cancellationToken);
        return facts.GetValueOrDefault(to) is { } described
            ? described.PreviousVersion
            : throw new UpstreamException(UpstreamFailure.NotFound, $"The upstream {provider.Ecosystem} registry has no {name} {to}.");
    }

    private async Task<IReadOnlyDictionary<string, SdkApprovedVersion>> ApprovedAsync(string ecosystem, string name, CancellationToken cancellationToken)
    {
        var approved = await sender.SendAsync(new GetApprovedVersions(ecosystem, name), cancellationToken);
        var usable = new Dictionary<string, SdkApprovedVersion>(StringComparer.Ordinal);
        foreach (var version in approved)
        {
            // A hash flock can't use is no approval at all, so that version is read like any other.
            if (Integrity.TryParse(version.Integrity, out var integrity))
            {
                usable[version.Version] = new SdkApprovedVersion(version.Version, integrity) { Files = version.Files };
            }
        }

        return usable;
    }

    private static async Task<(ArchiveSummary Summary, ArchiveContents Contents)> ReadAsync(
        IEcosystemProvider provider,
        string name,
        string version,
        IReadOnlyDictionary<string, SdkApprovedVersion> approved,
        CompareOptions settings,
        CancellationToken cancellationToken)
    {
        var approval = approved.GetValueOrDefault(version);
        var archive = await provider.OpenArchiveAsync(name, version, approval, cancellationToken)
            ?? throw new ArchiveException(GatewayErrors.NotComparable, $"flock doesn't compare {provider.Ecosystem} versions: they aren't one archive of code.");
        var contents = await ArchiveReader.ReadAsync(provider.Ecosystem, version, archive, settings, cancellationToken);
        var purl = PackageUrl.Create(provider.Ecosystem, name, version).ToString();
        return (new ArchiveSummary(purl, contents.FileName, contents.Integrity, approval is not null, contents.Files.Count, contents.Bytes), contents);
    }

    internal static VersionComparison Compare(string ecosystem, string name, (ArchiveSummary Summary, ArchiveContents Contents) before, (ArchiveSummary Summary, ArchiveContents Contents) after)
    {
        var old = before.Contents.Files;
        var now = after.Contents.Files;
        var added = now.Values.Where(f => !old.ContainsKey(f.Path)).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        var removed = old.Values.Where(f => !now.ContainsKey(f.Path)).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        var changed = now.Values.Where(f => old.TryGetValue(f.Path, out var was) && was.Sha256 != f.Sha256).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        var unchanged = now.Count - added.Count - changed.Count;

        var findings = new List<ContentFinding>();
        var seenBefore = old.Values.SelectMany(f => f.Indicators).ToHashSet();
        var reported = new HashSet<(string, string)>();
        foreach (var file in added.Concat(changed))
        {
            foreach (var indicator in file.Indicators.OrderBy(i => i.Code, StringComparer.Ordinal).ThenBy(i => i.Detail, StringComparer.Ordinal))
            {
                var code = indicator.Code;
                if (code == ContentScanner.InstallScript)
                {
                    code = seenBefore.Contains(indicator) ? "install-script-changed" : "install-script-added";
                    if (code == "install-script-changed" && file.Path == "package.json")
                    {
                        // The same npm script line as before: what it runs may have changed, which the files below show.
                        continue;
                    }
                }
                else if (code == ContentScanner.NativeBinary)
                {
                    code = old.ContainsKey(file.Path) ? "native-binary-changed" : ContentScanner.NativeBinary;
                }
                else if (code != ContentScanner.AddressesAi && seenBefore.Contains(indicator))
                {
                    // The older version already did this somewhere: not new.
                    continue;
                }

                if (reported.Add((code, indicator.Detail)))
                {
                    findings.Add(new ContentFinding(code, file.Path, indicator.Detail));
                }
            }
        }

        // An npm script that runs a file which changed is an install script that changed.
        foreach (var script in now.TryGetValue("package.json", out var manifest) ? manifest.Indicators.Where(i => i.Code == ContentScanner.InstallScript) : [])
        {
            foreach (var target in changed.Where(f => Mentions(script.Detail, f.Path)))
            {
                if (reported.Add(("install-script-changed", script.Detail)))
                {
                    findings.Add(new ContentFinding("install-script-changed", target.Path, script.Detail));
                }
            }
        }

        var ordered = findings
            .OrderBy(f => Array.IndexOf(Order, f.Code) is var i && i < 0 ? Order.Length : i)
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .ThenBy(f => f.Detail, StringComparer.Ordinal)
            .Take(MaxFindings)
            .ToList();

        return new VersionComparison(
            before.Summary,
            after.Summary,
            unchanged,
            [.. added.Take(MaxListed).Select(f => new FileChange(f.Path, null, f.Size))],
            [.. removed.Take(MaxListed).Select(f => new FileChange(f.Path, f.Size, null))],
            [.. changed.Take(MaxListed).Select(f => new FileChange(f.Path, old[f.Path].Size, f.Size))],
            ordered)
        {
            AddedCount = added.Count,
            RemovedCount = removed.Count,
            ChangedCount = changed.Count,
        };
    }

    private static bool Mentions(string script, string path) =>
        script.Split([' ', '"', '\'', '='], StringSplitOptions.RemoveEmptyEntries)
            .Any(word => word.TrimStart('.', '/') == path);

    [LoggerMessage(EventId = 3020, Level = LogLevel.Information, Message = "Compared {From} with {To}: {Added} added, {Removed} removed, {Changed} changed, {Findings} findings")]
    private static partial void LogCompared(ILogger logger, string from, string to, int added, int removed, int changed, int findings);

    [LoggerMessage(EventId = 3021, Level = LogLevel.Warning, Message = "Couldn't compare {Ecosystem} {Name} {Version}: {Reason}")]
    private static partial void LogNotCompared(ILogger logger, string ecosystem, string name, string version, string reason);
}
