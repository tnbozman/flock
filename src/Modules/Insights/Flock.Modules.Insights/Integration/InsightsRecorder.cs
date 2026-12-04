using Flock.BuildingBlocks.Events;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Insights.Services;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Insights.Integration;

/// <summary>Records every integration event flock raises: the audit trail, and the facts the dashboard is built from.</summary>
internal sealed class InsightsRecorder(IInsightsService service) :
    IIntegrationEventHandler<UserRegistered>,
    IIntegrationEventHandler<TeamProvisioned>,
    IIntegrationEventHandler<TeamRemoved>,
    IIntegrationEventHandler<PersonDeprovisioned>,
    IIntegrationEventHandler<RequestSubmitted>,
    IIntegrationEventHandler<RequestReassessed>,
    IIntegrationEventHandler<TreeApproved>,
    IIntegrationEventHandler<TreeRejected>,
    IIntegrationEventHandler<ReviewPolicyChanged>,
    IIntegrationEventHandler<RiskAccepted>,
    IIntegrationEventHandler<FlockScanned>,
    IIntegrationEventHandler<WatchFailed>,
    IIntegrationEventHandler<PackageVersionsChanged>,
    IIntegrationEventHandler<UpstreamMissing>,
    IIntegrationEventHandler<IntegrityMismatch>,
    IIntegrationEventHandler<FlockCounted>,
    IIntegrationEventHandler<GroupChanged>,
    IIntegrationEventHandler<RiskProfileApproved>,
    IIntegrationEventHandler<DaySealed>,
    IIntegrationEventHandler<ReleaseRecorded>,
    IIntegrationEventHandler<ApplicationExposureChanged>,
    IIntegrationEventHandler<VersionDeprecated>,
    IIntegrationEventHandler<NoteAdded>,
    IIntegrationEventHandler<FixAvailable>,
    IIntegrationEventHandler<AdvisoryFound>,
    IIntegrationEventHandler<RiskExpiring>
{
    public Task HandleAsync(CloudEvent<UserRegistered> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<TeamProvisioned> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<TeamRemoved> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<PersonDeprovisioned> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<RequestSubmitted> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<RequestReassessed> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<TreeApproved> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<TreeRejected> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<ReviewPolicyChanged> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<RiskAccepted> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<FlockScanned> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<WatchFailed> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<PackageVersionsChanged> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<UpstreamMissing> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<IntegrityMismatch> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<FlockCounted> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<GroupChanged> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<RiskProfileApproved> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<DaySealed> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<ReleaseRecorded> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<ApplicationExposureChanged> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<VersionDeprecated> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<NoteAdded> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<FixAvailable> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<AdvisoryFound> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    public Task HandleAsync(CloudEvent<RiskExpiring> envelope, CancellationToken cancellationToken) => service.RecordAsync(envelope, cancellationToken);

    /// <summary>Registers the recorder for every event type it records.</summary>
    public static void Register(IServiceCollection services)
    {
        services.AddScoped<InsightsRecorder>();
        foreach (var handler in typeof(InsightsRecorder).GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>)))
        {
            services.AddScoped(handler, sp => sp.GetRequiredService<InsightsRecorder>());
        }
    }
}
