using System.Diagnostics.Metrics;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Logging;
using SdkApprovedVersion = Flock.Providers.Sdk.ApprovedVersion;

namespace Flock.Modules.Gateway.Services;

/// <summary>What the gate decided, for the controller to write.</summary>
public abstract record GatewayOutcome;

/// <summary>Refused, with a stable error code from <c>docs/errors.md</c>.</summary>
public sealed record Refused(int Status, string Code, string Title, string Detail) : GatewayOutcome;

/// <summary>Filtered metadata to return as it is.</summary>
public sealed record ServeMetadata(byte[] Content, string ContentType) : GatewayOutcome;

/// <summary>An approved artifact to stream, verified against <see cref="Expected"/>.</summary>
public sealed record ServeArtifact(UpstreamArtifact Artifact, Integrity Expected, string Purl) : GatewayOutcome;

/// <summary>The gate's decisions. Fails closed: anything not positively approved is refused.</summary>
public interface IGatewayService
{
    IEcosystemProvider? FindProvider(string ecosystem);

    Task<GatewayOutcome> HandleAsync(IEcosystemProvider provider, string path, GatewayContext context, CancellationToken cancellationToken);

    /// <summary>Records that an artifact's bytes didn't match its approved hash.</summary>
    Task ReportDownloadMismatchAsync(string ecosystem, string purl, Integrity expected, CancellationToken cancellationToken);
}

internal sealed partial class GatewayService(
    IEnumerable<IEcosystemProvider> providers,
    ISender sender,
    IEventPublisher events,
    GatewayMetrics metrics,
    ILogger<GatewayService> logger) : IGatewayService
{
    public const string EventSource = "/flock/gateway";

    public IEcosystemProvider? FindProvider(string ecosystem) =>
        providers.FirstOrDefault(p => string.Equals(p.Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase));

    public async Task<GatewayOutcome> HandleAsync(IEcosystemProvider provider, string path, GatewayContext context, CancellationToken cancellationToken)
    {
        var request = provider.Parse(path);
        var outcome = request switch
        {
            MetadataRequest metadata => await MetadataAsync(provider, metadata, context, cancellationToken),
            ArtifactRequest artifact => await ArtifactAsync(provider, artifact, cancellationToken),
            ContentRequest content => await ContentAsync(provider, content, cancellationToken),

            // A document about the gate itself names no package, so there is nothing to decide.
            DocumentRequest document => provider.GetDocument(document, context) is { } written
                ? new ServeMetadata(written.Content, written.ContentType)
                : new Refused(404, "gateway.unsupported", "Not something flock serves", $"{document.Name} isn't something flock serves for {provider.Ecosystem}."),
            UnsupportedRequest unsupported => new Refused(404, "gateway.unsupported", "Not something flock serves", unsupported.Reason),
            _ => new Refused(404, "gateway.unsupported", "Not something flock serves", "The request wasn't understood."),
        };

        var kind = request switch { MetadataRequest => "metadata", ArtifactRequest or ContentRequest => "artifact", DocumentRequest => "document", _ => "other" };
        metrics.Decision(provider.Ecosystem, kind, outcome is Refused refused ? refused.Code : "served");
        return outcome;
    }

    private async Task<GatewayOutcome> MetadataAsync(IEcosystemProvider provider, MetadataRequest request, GatewayContext context, CancellationToken cancellationToken)
    {
        var approved = await ApprovedAsync(provider.Ecosystem, request.Name, cancellationToken);

        // Nothing approved means nothing to show: don't even ask upstream.
        if (approved.Count == 0 || (request.Version is not null && approved.All(a => a.Version != request.Version)))
        {
            var what = request.Version is null ? request.Name : $"{request.Name}@{request.Version}";
            LogNotInFlock(logger, provider.Ecosystem, what);
            return new Refused(404, "gateway.not-in-flock", "Not in the flock",
                $"No approved version of {what} is in the flock. Ask for it in flock to have it reviewed.");
        }

        ProviderMetadata metadata;
        try
        {
            metadata = await provider.GetMetadataAsync(request, approved, context, cancellationToken);
        }
        catch (UpstreamException ex)
        {
            return await UpstreamFailedAsync(provider.Ecosystem, request.Name, request.Version is null ? approved.Select(a => a.Version) : [request.Version], ex, cancellationToken);
        }

        foreach (var version in metadata.MissingUpstream)
        {
            await LostSheepAsync(provider.Ecosystem, request.Name, version, cancellationToken);
        }

        foreach (var version in metadata.IntegrityMismatches)
        {
            var purl = Purl(provider.Ecosystem, request.Name, version);
            var expected = approved.First(a => a.Version == version).Integrity.ToString();
            LogIntegrityMismatch(logger, purl, "metadata");
            await events.PublishAsync(EventSource, new IntegrityMismatch(purl, expected, "metadata"), cancellationToken);
        }

        return new ServeMetadata(metadata.Content, metadata.ContentType);
    }

    private async Task<GatewayOutcome> ArtifactAsync(IEcosystemProvider provider, ArtifactRequest request, CancellationToken cancellationToken)
    {
        var purl = Purl(provider.Ecosystem, request.Name, request.Version);
        var approved = (await ApprovedAsync(provider.Ecosystem, request.Name, cancellationToken))
            .FirstOrDefault(a => a.Version == request.Version);
        if (approved is null)
        {
            var status = await sender.SendAsync(new GetPackageStatus(purl), cancellationToken);
            LogArtifactRefused(logger, purl, status.State);
            return new Refused(403, "gateway.not-approved", "Not approved", await ExplainAsync($"{request.Name}@{request.Version}", status, cancellationToken));
        }

        try
        {
            var opened = await provider.OpenApprovedArtifactAsync(request, approved, cancellationToken);
            if (opened is null)
            {
                LogArtifactRefused(logger, purl, PackageState.Unknown);
                return new Refused(403, "gateway.not-approved", "Not approved",
                    $"{request.FileName} isn't one of the files approved for {request.Name}@{request.Version}. Ask for it in flock to have it reviewed.");
            }

            return new ServeArtifact(opened.Artifact, opened.Expected, purl);
        }
        catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.Mismatch)
        {
            LogIntegrityMismatch(logger, purl, "metadata");
            await events.PublishAsync(EventSource, new IntegrityMismatch(purl, approved.Integrity.ToString(), "metadata"), cancellationToken);
            return new Refused(502, "gateway.integrity-mismatch", "Integrity mismatch",
                $"What upstream publishes for {purl} no longer matches the hash recorded at approval. Nothing was served.");
        }
        catch (UpstreamException ex)
        {
            return await UpstreamFailedAsync(provider.Ecosystem, request.Name, [request.Version], ex, cancellationToken);
        }
    }

    /// <summary>
    /// Content addressed by its own digest or a tag (OCI manifests and layers). The provider says which
    /// approved version it belongs to; content that belongs to none is refused.
    /// </summary>
    private async Task<GatewayOutcome> ContentAsync(IEcosystemProvider provider, ContentRequest request, CancellationToken cancellationToken)
    {
        var what = OciStyle(request);
        var approved = await ApprovedAsync(provider.Ecosystem, request.Name, cancellationToken);
        if (approved.Count == 0 && request.Kind == ContentKind.Manifest && request.Reference.Contains(':', StringComparison.Ordinal))
        {
            // A digest flock has decided on (quarantined, rejected, lost) says so, and how to get out.
            var purl = Purl(provider.Ecosystem, request.Name, request.Reference);
            var status = await sender.SendAsync(new GetPackageStatus(purl), cancellationToken);
            if (status.State != PackageState.Unknown)
            {
                LogArtifactRefused(logger, purl, status.State);
                return new Refused(403, "gateway.not-approved", "Not approved", await ExplainAsync(what, status, cancellationToken));
            }
        }

        if (approved.Count == 0)
        {
            LogNotInFlock(logger, provider.Ecosystem, what);
            return new Refused(404, "gateway.not-in-flock", "Not in the flock",
                $"No approved version of {request.Name} is in the flock, so {what} can't be pulled. Ask for it in flock, pinned by digest, to have it reviewed.");
        }

        ContentAnswer answer;
        try
        {
            answer = await provider.OpenApprovedContentAsync(request, approved, cancellationToken);
        }
        catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.Mismatch)
        {
            var purl = Purl(provider.Ecosystem, request.Name, request.Reference);
            LogIntegrityMismatch(logger, purl, "metadata");
            await events.PublishAsync(EventSource, new IntegrityMismatch(purl, request.Reference, "metadata"), cancellationToken);
            return new Refused(502, "gateway.integrity-mismatch", "Integrity mismatch",
                $"What upstream serves for {what} doesn't match its digest. Nothing was served.");
        }
        catch (UpstreamException ex)
        {
            // Only an approved version itself going missing makes a lost sheep; a layer can't be one.
            var lost = approved.Select(a => a.Version).Where(v => v == request.Reference).ToList();
            return await UpstreamFailedAsync(provider.Ecosystem, request.Name, lost, ex, cancellationToken);
        }

        switch (answer)
        {
            case ApprovedContent served:
                return new ServeArtifact(served.Artifact, served.Expected, Purl(provider.Ecosystem, request.Name, served.Version));
            case ContentRefused { Version: { } version } refused:
                var purl = Purl(provider.Ecosystem, request.Name, version);
                var status = await sender.SendAsync(new GetPackageStatus(purl), cancellationToken);
                LogArtifactRefused(logger, purl, status.State);
                var explained = await ExplainAsync($"{request.Name}@{version}", status, cancellationToken);
                // A tag is a pointer: say where it points before saying where that stands.
                return new Refused(403, "gateway.not-approved", "Not approved",
                    request.Reference == version ? explained : $"{refused.Reason} {explained}");
            case ContentRefused refused:
                var unknown = Purl(provider.Ecosystem, request.Name, request.Reference);
                LogArtifactRefused(logger, unknown, PackageState.Unknown);
                return new Refused(403, "gateway.not-approved", "Not approved", $"{refused.Reason} Ask for the image in flock, pinned by digest, to have it reviewed.");
            default:
                return new Refused(403, "gateway.not-approved", "Not approved", $"{what} isn't in the flock.");
        }
    }

    private static string OciStyle(ContentRequest request) =>
        request.Reference.Contains(':', StringComparison.Ordinal) ? $"{request.Name}@{request.Reference}" : $"{request.Name}:{request.Reference}";

    public async Task ReportDownloadMismatchAsync(string ecosystem, string purl, Integrity expected, CancellationToken cancellationToken)
    {
        LogIntegrityMismatch(logger, purl, "download");
        metrics.Decision(ecosystem, "artifact", "gateway.integrity-mismatch");
        await events.PublishAsync(EventSource, new IntegrityMismatch(purl, expected.ToString(), "download"), cancellationToken);
    }

    private async Task<IReadOnlyList<SdkApprovedVersion>> ApprovedAsync(string ecosystem, string name, CancellationToken cancellationToken)
    {
        var approved = await sender.SendAsync(new GetApprovedVersions(ecosystem, name), cancellationToken);
        var usable = new List<SdkApprovedVersion>();
        foreach (var version in approved)
        {
            // A hash flock can't use is treated as no approval at all.
            if (Integrity.TryParse(version.Integrity, out var integrity))
            {
                usable.Add(new SdkApprovedVersion(version.Version, integrity) { Files = version.Files });
            }
            else
            {
                LogUnusableHash(logger, Purl(ecosystem, name, version.Version));
            }
        }

        return usable;
    }

    private async Task<GatewayOutcome> UpstreamFailedAsync(string ecosystem, string name, IEnumerable<string> versions, UpstreamException ex, CancellationToken cancellationToken)
    {
        if (ex.Failure == UpstreamFailure.NotFound)
        {
            foreach (var version in versions)
            {
                await LostSheepAsync(ecosystem, name, version, cancellationToken);
            }

            return new Refused(404, "gateway.missing-upstream", "Gone upstream",
                $"The upstream registry no longer has {name}. flock keeps no copies, so it has to leave the flock.");
        }

        LogUpstreamFailed(logger, ex, ecosystem, name, ex.Failure);
        return new Refused(502, "gateway.upstream-unavailable", "Upstream registry unavailable",
            $"The upstream {ecosystem} registry didn't give a usable answer for {name}. Nothing was served; try again shortly.");
    }

    private async Task LostSheepAsync(string ecosystem, string name, string version, CancellationToken cancellationToken)
    {
        var purl = Purl(ecosystem, name, version);
        LogLostSheep(logger, purl);
        await events.PublishAsync(EventSource, new UpstreamMissing(purl), cancellationToken);
    }

    /// <summary>Why a version can't be installed and what to do instead; for a quarantined one, its fix path.</summary>
    private async Task<string> ExplainAsync(string what, PackageStatus status, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(status.Reason) ? string.Empty : $" {status.Reason.TrimEnd('.')}.";
        var instead = status.Alternatives.Count > 0 ? $" Use {status.Alternatives[0]} instead." : string.Empty;
        var pending = status.PendingRequestId is { } id ? $" A request for it is waiting for review ({id})." : string.Empty;
        return status.State switch
        {
            PackageState.Quarantined => $"{what} is in quarantine until a risk assessment clears it.{reason}{await FixAsync(status.Purl, cancellationToken) ?? instead}",
            PackageState.MissingUpstream => $"{what} is gone upstream and is leaving the flock.{reason}{instead}",
            PackageState.Rejected => $"{what} was rejected.{reason}{instead}",
            PackageState.Approved => $"{what} is approved but has no usable recorded hash, so flock won't serve it.",
            _ => $"{what} isn't in the flock.{instead}{(pending.Length > 0 ? pending : " Ask for it in flock to have it reviewed.")}",
        };
    }

    /// <summary>
    /// The way out of quarantine, in one line, or null when it can't be worked out. Telling a developer what
    /// to do is a courtesy: if the advisories can't be read, the refusal stands without it.
    /// </summary>
    private async Task<string?> FixAsync(string purl, CancellationToken cancellationToken)
    {
        var path = await sender.SendAsync(new GetFixPath(purl), cancellationToken);
        if (path is not { IsSuccess: true, Value: { Kind: not FixKind.NothingToFix } fix })
        {
            return null;
        }

        return fix.Command is null ? $" Fix: {fix.Summary}" : $" Fix: {fix.Summary} ({fix.Command})";
    }

    internal static string Purl(string ecosystem, string name, string? version) =>
        PackageUrl.Create(ecosystem, name, version).ToString();

    [LoggerMessage(EventId = 3001, Level = LogLevel.Information, Message = "Refused {Ecosystem} metadata for {Package}: not in the flock")]
    private static partial void LogNotInFlock(ILogger logger, string ecosystem, string package);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Information, Message = "Refused download of {Purl}: {State}")]
    private static partial void LogArtifactRefused(ILogger logger, string purl, PackageState state);

    [LoggerMessage(EventId = 3003, Level = LogLevel.Warning, Message = "Lost sheep: {Purl} is approved but gone upstream")]
    private static partial void LogLostSheep(ILogger logger, string purl);

    [LoggerMessage(EventId = 3004, Level = LogLevel.Error, Message = "Integrity mismatch for {Purl} in {Where}: upstream doesn't match the approved hash")]
    private static partial void LogIntegrityMismatch(ILogger logger, string purl, string where);

    [LoggerMessage(EventId = 3005, Level = LogLevel.Warning, Message = "Upstream {Ecosystem} registry failed ({Failure}) for {Package}")]
    private static partial void LogUpstreamFailed(ILogger logger, Exception exception, string ecosystem, string package, UpstreamFailure failure);

    [LoggerMessage(EventId = 3006, Level = LogLevel.Error, Message = "{Purl} is approved with a hash flock can't use; treating it as not approved")]
    private static partial void LogUnusableHash(ILogger logger, string purl);
}

/// <summary>Gate decisions as OpenTelemetry metrics (meter <c>Flock.Gateway</c>).</summary>
public sealed class GatewayMetrics : IDisposable
{
    public const string MeterName = "Flock.Gateway";
    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _decisions;

    public GatewayMetrics() =>
        _decisions = _meter.CreateCounter<long>("flock.gateway.decisions", description: "Requests the gate answered, by outcome");

    public void Decision(string ecosystem, string kind, string outcome) =>
        _decisions.Add(1, new("ecosystem", ecosystem), new("kind", kind), new("outcome", outcome));

    public void Dispose() => _meter.Dispose();
}
