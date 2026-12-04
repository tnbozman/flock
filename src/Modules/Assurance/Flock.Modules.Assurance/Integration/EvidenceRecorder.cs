using System.Text.Json.Nodes;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Assurance.Integration;

/// <summary>
/// Keeps the facts a day's checks are built from. Each event is recorded once however often the outbox
/// delivers it, with the lockfile projects it concerns so evidence can be scoped to a group.
/// </summary>
internal sealed class EvidenceRecorder(IEvidenceRepository repository, IRiskProfileService profiles, ISender sender) :
    IIntegrationEventHandler<RequestSubmitted>,
    IIntegrationEventHandler<TreeApproved>,
    IIntegrationEventHandler<TreeRejected>,
    IIntegrationEventHandler<PackageVersionsChanged>,
    IIntegrationEventHandler<IntegrityMismatch>,
    IIntegrationEventHandler<UpstreamMissing>,
    IIntegrationEventHandler<ReviewPolicyChanged>,
    IIntegrationEventHandler<RiskAccepted>,
    IIntegrationEventHandler<FlockScanned>,
    IIntegrationEventHandler<WatchFailed>,
    IIntegrationEventHandler<FlockCounted>,
    IIntegrationEventHandler<PersonDeprovisioned>
{
    private const int MaxUsageLookups = 50;

    public Task HandleAsync(CloudEvent<RequestSubmitted> envelope, CancellationToken cancellationToken) =>
        RecordAsync(envelope, FactKinds.RequestSubmitted, envelope.Data.RequestId.ToString(), envelope.Data.RequestedBy, [envelope.Data.Project],
            new JsonObject { ["ecosystem"] = envelope.Data.Ecosystem, ["tier"] = envelope.Data.Tier?.ToString().ToLowerInvariant() }, cancellationToken);

    public async Task HandleAsync(CloudEvent<TreeApproved> envelope, CancellationToken cancellationToken) =>
        await RecordAsync(envelope, FactKinds.TreeApproved, envelope.Data.RequestId.ToString(), envelope.Data.Reviewer,
            await ProjectsOfRequestAsync(envelope.Data.RequestId, cancellationToken),
            new JsonObject { ["byPolicy"] = envelope.Data.ByPolicy, ["count"] = envelope.Data.ApprovedCount }, cancellationToken);

    public async Task HandleAsync(CloudEvent<TreeRejected> envelope, CancellationToken cancellationToken) =>
        await RecordAsync(envelope, FactKinds.TreeRejected, envelope.Data.RequestId.ToString(), envelope.Data.Reviewer,
            await ProjectsOfRequestAsync(envelope.Data.RequestId, cancellationToken), [], cancellationToken);

    public async Task HandleAsync(CloudEvent<PackageVersionsChanged> envelope, CancellationToken cancellationToken)
    {
        var data = envelope.Data;
        var projects = data.RequestId is { } request
            ? await ProjectsOfRequestAsync(request, cancellationToken)
            : await UsageAsync(data.Purls, cancellationToken);
        await RecordAsync(envelope, FactKinds.VersionsChanged, envelope.Subject, data.DecidedBy, projects, new JsonObject
        {
            ["outcome"] = data.Outcome,
            ["requestId"] = data.RequestId?.ToString(),
            ["versions"] = Math.Max(data.Purls.Count, data.Names.Count),
        }, cancellationToken);
    }

    public async Task HandleAsync(CloudEvent<IntegrityMismatch> envelope, CancellationToken cancellationToken) =>
        await RecordAsync(envelope, FactKinds.IntegrityMismatch, envelope.Data.Purl, "the gate", await UsageAsync([envelope.Data.Purl], cancellationToken),
            new JsonObject { ["where"] = envelope.Data.Where }, cancellationToken);

    public async Task HandleAsync(CloudEvent<UpstreamMissing> envelope, CancellationToken cancellationToken) =>
        await RecordAsync(envelope, FactKinds.UpstreamMissing, envelope.Data.Purl, envelope.Data.NoticedBy, await UsageAsync([envelope.Data.Purl], cancellationToken), [], cancellationToken);

    public async Task HandleAsync(CloudEvent<ReviewPolicyChanged> envelope, CancellationToken cancellationToken)
    {
        var live = await profiles.LivePolicyAsync(cancellationToken);
        await RecordAsync(envelope, FactKinds.PolicyChanged, envelope.Data.Setting, envelope.Data.ChangedBy, [],
            new JsonObject { ["sha256"] = live.Sha256, ["setting"] = envelope.Data.Setting, ["value"] = envelope.Data.Value }, cancellationToken);
    }

    public async Task HandleAsync(CloudEvent<RiskAccepted> envelope, CancellationToken cancellationToken) =>
        await RecordAsync(envelope, FactKinds.RiskAccepted, envelope.Subject, envelope.Data.AssessedBy, await UsageAsync([envelope.Subject], cancellationToken),
            new JsonObject { ["untilMs"] = envelope.Data.Until.ToUnixTimeMilliseconds() }, cancellationToken);

    public Task HandleAsync(CloudEvent<FlockScanned> envelope, CancellationToken cancellationToken) =>
        RecordAsync(envelope, FactKinds.FlockScanned, "flock", envelope.Data.By, [], new JsonObject
        {
            ["checked"] = envelope.Data.Checked,
            ["affected"] = envelope.Data.Affected,
            ["quarantined"] = envelope.Data.Quarantined,
            ["severeFound"] = envelope.Data.SevereFound,
        }, cancellationToken);

    public Task HandleAsync(CloudEvent<WatchFailed> envelope, CancellationToken cancellationToken) =>
        RecordAsync(envelope, FactKinds.WatchFailed, "flock", "the hourly watch", [], [], cancellationToken);

    public Task HandleAsync(CloudEvent<FlockCounted> envelope, CancellationToken cancellationToken) =>
        RecordAsync(envelope, FactKinds.FlockCounted, "flock", envelope.Data.By, [], new JsonObject
        {
            ["checked"] = envelope.Data.Checked,
            ["lost"] = envelope.Data.Lost,
            ["changed"] = envelope.Data.Changed,
        }, cancellationToken);

    public Task HandleAsync(CloudEvent<PersonDeprovisioned> envelope, CancellationToken cancellationToken) =>
        RecordAsync(envelope, FactKinds.PersonDeprovisioned, envelope.Data.PersonId, envelope.Data.Name, [], [], cancellationToken);

    private async Task RecordAsync<T>(CloudEvent<T> envelope, string kind, string subject, string actor, IEnumerable<string> projects, JsonObject data, CancellationToken cancellationToken)
        where T : IIntegrationEvent
    {
        await repository.AddFactAsync(new EvidenceFactRecord
        {
            Id = envelope.Id,
            Kind = kind,
            Subject = Cut(subject, 640),
            Actor = Cut(actor, 256),
            Projects = Cut(string.Join('\n', projects.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), 4000),
            Data = data.ToJsonString(),
            OccurredAtMs = envelope.Time.ToUnixTimeMilliseconds(),
        }, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> ProjectsOfRequestAsync(Guid requestId, CancellationToken cancellationToken) =>
        await repository.FindFactAsync(FactKinds.RequestSubmitted, requestId.ToString(), cancellationToken) is { } submitted
            ? FactProjects(submitted)
            : [];

    /// <summary>The projects that asked for these versions, as Intake knows them.</summary>
    private async Task<IReadOnlyList<string>> UsageAsync(IReadOnlyList<string> purls, CancellationToken cancellationToken)
    {
        var projects = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var purl in purls.Take(MaxUsageLookups))
        {
            if (PackageUrl.TryParse(purl, out var parsed) && parsed.Version is { } version)
            {
                foreach (var usage in await sender.SendAsync(new FindUsage(parsed.Type, parsed.FullName, version), cancellationToken))
                {
                    projects.Add(usage.Project);
                }
            }
        }

        return [.. projects];
    }

    internal static IReadOnlyList<string> FactProjects(EvidenceFactRecord fact) => fact.Projects.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string Cut(string value, int length) => value.Length <= length ? value : value[..length];

    /// <summary>Registers the recorder for every event type it records.</summary>
    public static void Register(IServiceCollection services)
    {
        services.AddScoped<EvidenceRecorder>();
        foreach (var handler in typeof(EvidenceRecorder).GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>)))
        {
            services.AddScoped(handler, sp => sp.GetRequiredService<EvidenceRecorder>());
        }
    }
}

/// <summary>The kinds of fact a day's checks are built from.</summary>
public static class FactKinds
{
    public const string RequestSubmitted = "request-submitted";
    public const string TreeApproved = "tree-approved";
    public const string TreeRejected = "tree-rejected";
    public const string VersionsChanged = "versions-changed";
    public const string IntegrityMismatch = "integrity-mismatch";
    public const string UpstreamMissing = "upstream-missing";
    public const string PolicyChanged = "policy-changed";

    /// <summary>The sealer saw a review policy different from the last one noted (a change made in configuration, say).</summary>
    public const string PolicyObserved = "policy-observed";
    public const string RiskAccepted = "risk-accepted";
    public const string FlockScanned = "flock-scanned";
    public const string WatchFailed = "watch-failed";
    public const string FlockCounted = "flock-counted";
    public const string PersonDeprovisioned = "person-deprovisioned";

    /// <summary>Facts about flock as a whole, which count in every scope.</summary>
    public static readonly IReadOnlySet<string> PlatformWide = new HashSet<string>(StringComparer.Ordinal)
    {
        PolicyChanged, PolicyObserved, FlockScanned, WatchFailed, FlockCounted, PersonDeprovisioned,
    };
}
