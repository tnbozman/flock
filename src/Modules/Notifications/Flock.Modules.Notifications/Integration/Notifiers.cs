using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Packages;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Notifications.Contracts;
using Flock.Modules.Notifications.Services;
using Flock.Modules.Review.Contracts;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Notifications.Integration;

/// <summary>
/// Turns what happens in flock into notifications for the people it concerns. A notification that
/// can't be raised is logged, never allowed to undo what happened.
/// </summary>
internal sealed partial class Notifier(INotificationService notifications, ISender sender, ILogger<Notifier> logger) :
    IIntegrationEventHandler<PackageVersionsChanged>,
    IIntegrationEventHandler<RequestSubmitted>,
    IIntegrationEventHandler<TreeApproved>,
    IIntegrationEventHandler<TreeRejected>,
    IIntegrationEventHandler<IntegrityMismatch>,
    IIntegrationEventHandler<WatchFailed>,
    IIntegrationEventHandler<DaySealed>,
    IIntegrationEventHandler<ApplicationExposureChanged>,
    IIntegrationEventHandler<FixAvailable>,
    IIntegrationEventHandler<AdvisoryFound>,
    IIntegrationEventHandler<RiskExpiring>
{
    public Task HandleAsync(CloudEvent<PackageVersionsChanged> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, async () =>
        {
            var changed = envelope.Data;
            foreach (var purl in changed.Purls)
            {
                if (!PackageUrl.TryParse(purl, out var parsed) || parsed.Version is null)
                {
                    continue;
                }

                var what = $"{parsed.FullName}@{parsed.Version}";
                var status = await sender.SendAsync(new GetPackageStatus(purl), cancellationToken);
                var requesters = await sender.SendAsync(new FindRequesters(parsed.Type, parsed.FullName, parsed.Version), cancellationToken);
                var projects = requesters.Count == 0 ? string.Empty : $" It's used by {string.Join(", ", requesters.Select(r => r.Project).Distinct(StringComparer.Ordinal))}.";
                switch (changed.Outcome)
                {
                    case "Quarantined":
                        await notifications.RaiseAsync(
                            new NotificationDraft(NotificationKinds.Quarantined, purl, $"{what} is quarantined",
                                $"{status.Reason ?? "A severe advisory affects it."}{projects} Installs of it are refused until a cyber lead assesses it.",
                                $"/advisories?purl={Uri.EscapeDataString(purl)}"),
                            [.. People(requesters), .. Teams(requesters), new RoleAudience(FlockRoles.CyberLead)],
                            cancellationToken);
                        break;
                    case "MissingUpstream":
                        await notifications.RaiseAsync(
                            new NotificationDraft(NotificationKinds.Lost, purl, $"{what} is a lost sheep",
                                $"It was deleted or yanked upstream, so it has left the flock: flock keeps no copies.{projects} Move to another version; the Packages page lists the ones in the flock.",
                                $"/packages?q={Uri.EscapeDataString(parsed.FullName)}"),
                            [.. People(requesters), .. Teams(requesters), .. Leads(requesters)],
                            cancellationToken);
                        break;
                }
            }
        });

    public Task HandleAsync(CloudEvent<RequestSubmitted> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, async () =>
        {
            var submitted = envelope.Data;

            // A green tree joins on its own; nobody needs to look.
            if (submitted.ToReviewCount == 0 || submitted.Tier is null or Tier.Green)
            {
                return;
            }

            var id = submitted.RequestId.ToString();
            var link = $"/requests/{id}";
            await notifications.RaiseAsync(
                new NotificationDraft(NotificationKinds.RequestWaiting, id, $"{submitted.Project} is waiting for a review",
                    $"{submitted.RequestedBy} asked for {submitted.ToReviewCount} new {submitted.Ecosystem} versions ({submitted.Tier.ToString()!.ToLowerInvariant()} tier).", link),
                [submitted.TeamId is { } team ? new TeamAudience(team, FlockRoles.TeamLead) : new RoleAudience(FlockRoles.TeamLead)], cancellationToken);
            if (submitted.Tier == Tier.Red)
            {
                await notifications.RaiseAsync(
                    new NotificationDraft(NotificationKinds.RequestWaiting, id, $"{submitted.Project} needs a risk assessment",
                        $"{submitted.RequestedBy}'s request holds versions with severe advisories. Nobody can approve it until a cyber lead assesses them.", link),
                    [new RoleAudience(FlockRoles.CyberLead)], cancellationToken);
            }
        });

    public Task HandleAsync(CloudEvent<TreeApproved> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, async () =>
        {
            if (await sender.SendAsync(new GetRequest(envelope.Data.RequestId), cancellationToken) is not { } request)
            {
                return;
            }

            await notifications.RaiseAsync(
                new NotificationDraft(NotificationKinds.RequestApproved, request.Summary.Id.ToString(), $"{request.Summary.Project} is approved",
                    $"{envelope.Data.Reviewer} approved it: {envelope.Data.ApprovedCount} new versions joined the flock.", $"/requests/{request.Summary.Id}"),
                [new PersonAudience(request.Summary.RequestedById)], cancellationToken);
        });

    public Task HandleAsync(CloudEvent<TreeRejected> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, async () =>
        {
            if (await sender.SendAsync(new GetRequest(envelope.Data.RequestId), cancellationToken) is not { } request)
            {
                return;
            }

            var instead = envelope.Data.Alternative is { } alternative ? $" Use {alternative} instead." : string.Empty;
            await notifications.RaiseAsync(
                new NotificationDraft(NotificationKinds.RequestRejected, request.Summary.Id.ToString(), $"{request.Summary.Project} was rejected",
                    $"{envelope.Data.Reviewer}: {envelope.Data.Reason}{instead}", $"/requests/{request.Summary.Id}"),
                [new PersonAudience(request.Summary.RequestedById)], cancellationToken);
        });

    public Task HandleAsync(CloudEvent<IntegrityMismatch> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, () => notifications.RaiseAsync(
            new NotificationDraft(NotificationKinds.UpstreamChanged, envelope.Data.Purl, $"Upstream changed {envelope.Data.Purl}",
                $"What upstream publishes no longer matches the hash recorded at approval ({envelope.Data.Where}). The gate refuses to serve it. This is how tampering upstream shows; look before anyone asks for it again.",
                $"/advisories?purl={Uri.EscapeDataString(envelope.Data.Purl)}"),
            [new RoleAudience(FlockRoles.CyberLead)], cancellationToken));

    public Task HandleAsync(CloudEvent<WatchFailed> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, () => notifications.RaiseAsync(
            new NotificationDraft(NotificationKinds.WatchFailing, "watch", "The hourly watch can't scan the flock",
                $"{envelope.Data.Reason} New advisories won't quarantine anything until it answers again. Nothing new can join meanwhile either: the vet check fails closed.",
                "/advisories"),
            [new RoleAudience(FlockRoles.CyberLead)], cancellationToken));

    public Task HandleAsync(CloudEvent<DaySealed> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, async () =>
        {
            var day = envelope.Data;
            var subject = $"evidence:{day.Date}";
            var outcome = day.Failed == 0 ? $"all {day.Passed} automated checks passed" : $"{day.Failed} checks failed ({string.Join(", ", day.FailedChecks)}), {day.Passed} passed";
            await notifications.RaiseAsync(
                new NotificationDraft(NotificationKinds.EvidenceSealed, subject, $"Evidence for {day.Date} is sealed",
                    $"{char.ToUpperInvariant(outcome[0])}{outcome[1..]}. Signed statement sha256 {day.Sha256}" + (day.Changed ? "; an outcome changed since the day before." : "; no outcome changed."),
                    $"/api/v1/evidence/days/{day.Date}"),
                [new WebhooksOnlyAudience()], cancellationToken);
            if (day.Failed > 0)
            {
                await notifications.RaiseAsync(
                    new NotificationDraft(NotificationKinds.EvidenceFailed, subject, $"{day.Failed} governance checks failed on {day.Date}",
                        $"Failed: {string.Join(", ", day.FailedChecks)}. The day is sealed as it was; what happens next is yours to record in your GRC platform.",
                        $"/evidence?date={day.Date}"),
                    [new RoleAudience(FlockRoles.CyberLead)], cancellationToken);
            }
        });

    public Task HandleAsync(CloudEvent<ApplicationExposureChanged> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, async () =>
        {
            var app = envelope.Data;
            if (app.NewlyOverdue.Count == 0)
            {
                return;
            }

            var what = app.NewlyOverdue.Count == 1 ? "A fix" : $"{app.NewlyOverdue.Count} fixes";
            await notifications.RaiseAsync(
                new NotificationDraft(NotificationKinds.FixOverdue, $"group:{app.Key}:{envelope.Id}", $"{what} in {app.Name} went past the patch window",
                    $"{string.Join("; ", app.NewlyOverdue.Take(5))}{(app.NewlyOverdue.Count > 5 ? $" and {app.NewlyOverdue.Count - 5} more" : string.Empty)}. Ship a release that takes the fix, or ask a cyber lead to assess the risk.",
                    $"/groups?app={Uri.EscapeDataString(app.Key)}"),
                app.OwnerTeamId is { } team ? [new TeamAudience(team), new TeamAudience(team, FlockRoles.TeamLead)] : [new RoleAudience(FlockRoles.TeamLead)],
                cancellationToken);
        });

    public Task HandleAsync(CloudEvent<FixAvailable> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, async () =>
        {
            var fix = envelope.Data;
            if (!PackageUrl.TryParse(fix.Purl, out var parsed) || parsed.Version is null || !PackageUrl.TryParse(fix.FixPurl, out var target))
            {
                return;
            }

            var requesters = await sender.SendAsync(new FindRequesters(parsed.Type, parsed.FullName, parsed.Version), cancellationToken);
            var next = fix.Standing switch
            {
                FixStanding.InFlock => "It's in the flock: move to it now.",
                FixStanding.Requested => "Someone has asked for it; it's waiting for review.",
                _ => "Nobody has asked for it yet: request it to move.",
            };
            await notifications.RaiseAsync(
                new NotificationDraft(NotificationKinds.FixAvailable, $"{fix.Purl} {fix.FixPurl}", $"{parsed.FullName} {target.Version} fixes quarantined {parsed.Version}",
                    $"{parsed.FullName}@{target.Version} fixes {string.Join(", ", fix.AdvisoryIds)}. {next}",
                    $"/advisories?purl={Uri.EscapeDataString(fix.Purl)}"),
                [.. People(requesters), .. Teams(requesters)], cancellationToken);
        });

    public Task HandleAsync(CloudEvent<AdvisoryFound> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, async () =>
        {
            var found = envelope.Data;
            if (!PackageUrl.TryParse(found.Purl, out var parsed) || parsed.Version is null)
            {
                return;
            }

            // Their teams hear; someone who asked without a team hears for themselves.
            var requesters = await sender.SendAsync(new FindRequesters(parsed.Type, parsed.FullName, parsed.Version), cancellationToken);
            var fixedIn = found.FixedIn is { } version ? $" {version} fixes it." : " No fixed version yet.";
            await notifications.RaiseAsync(
                new NotificationDraft(NotificationKinds.AdvisoryFound, $"{found.Purl} {found.AdvisoryId}", $"{found.AdvisoryId} affects {parsed.FullName}@{parsed.Version}",
                    $"{found.Severity} severity, not enough to quarantine it: it still installs. {found.Summary}{fixedIn}",
                    $"/advisories?purl={Uri.EscapeDataString(found.Purl)}"),
                [.. Teams(requesters), .. People(requesters.Where(r => r.TeamId is null).ToList())], cancellationToken);
        });

    public Task HandleAsync(CloudEvent<RiskExpiring> envelope, CancellationToken cancellationToken) =>
        Safely(envelope.Type, () => notifications.RaiseAsync(
            new NotificationDraft(NotificationKinds.RiskExpiring, $"{envelope.Data.Purl} {envelope.Data.AssessmentId}", $"The accepted risk on {envelope.Data.Purl} runs out {envelope.Data.Until:yyyy-MM-dd}",
                $"{envelope.Data.AssessedBy} accepted {string.Join(", ", envelope.Data.AdvisoryIds)}. After {envelope.Data.Until:yyyy-MM-dd} the version is quarantined again unless a cyber lead assesses it afresh.",
                $"/advisories?purl={Uri.EscapeDataString(envelope.Data.Purl)}"),
            [new RoleAudience(FlockRoles.CyberLead)], cancellationToken));

    private static IEnumerable<Audience> People(IReadOnlyList<Requester> requesters) =>
        requesters.Select(r => (Audience)new PersonAudience(r.Id));

    /// <summary>The teams the version was asked for: everyone in them hears.</summary>
    private static IEnumerable<Audience> Teams(IReadOnlyList<Requester> requesters) =>
        requesters.Where(r => r.TeamId is not null).Select(r => (Audience)new TeamAudience(r.TeamId!.Value));

    /// <summary>The leads of those teams, or every team lead when it was asked for without a team.</summary>
    private static IEnumerable<Audience> Leads(IReadOnlyList<Requester> requesters) =>
        requesters.Count > 0 && requesters.All(r => r.TeamId is not null)
            ? requesters.Select(r => (Audience)new TeamAudience(r.TeamId!.Value, FlockRoles.TeamLead))
            : [new RoleAudience(FlockRoles.TeamLead)];

    private async Task Safely(string eventType, Func<Task> raise)
    {
        try
        {
            await raise();
        }
#pragma warning disable CA1031 // A notification must never undo what it's about.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex, eventType);
        }
    }

    [LoggerMessage(EventId = 8010, Level = LogLevel.Error, Message = "Couldn't raise notifications for {EventType}")]
    private static partial void LogFailed(ILogger logger, Exception exception, string eventType);
}
