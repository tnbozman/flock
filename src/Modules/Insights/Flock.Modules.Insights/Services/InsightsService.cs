using System.Globalization;
using System.Text;
using System.Text.Json;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Insights.Contracts;
using Flock.Modules.Insights.Data;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Insights.Services;

/// <summary>Requests in a window: how many arrived, how they were decided, and how fast.</summary>
public sealed record RequestTotals(
    int Submitted,
    int Approved,
    int AutoApproved,
    int Rejected,
    int Pending,
    double? MedianHoursToDecision,
    double? AutoApprovalRate);

/// <summary>One ecosystem's requests in the window.</summary>
public sealed record EcosystemTotals(string Ecosystem, int Submitted, int Approved, int Rejected, int Pending, double? MedianHoursToDecision);

/// <summary>How often a signal sent a version to review.</summary>
public sealed record SignalCount(string Code, int Versions);

/// <summary>What kept the flock safe in the window.</summary>
public sealed record SafetyTotals(int Quarantined, int RiskAccepted, int LostSheep, int IntegrityMismatches, int WatchFailures, int Scans, int HeadCounts);

/// <summary>One day's requests.</summary>
public sealed record DayTotals(DateOnly Day, int Submitted, int Approved, int Rejected);

/// <summary>The dashboard: the health of the herd, built from the events flock has raised.</summary>
public sealed record Dashboard(
    int Days,
    DateTimeOffset From,
    DateTimeOffset To,
    RequestTotals Requests,
    IReadOnlyList<EcosystemTotals> ByEcosystem,
    IReadOnlyDictionary<string, int> Tiers,
    IReadOnlyList<SignalCount> TopSignals,
    SafetyTotals Safety,
    IReadOnlyList<DayTotals> Daily,
    IReadOnlyList<string> Highlights)
{
    /// <summary>The group the requests were narrowed to, if any. Safety counts are always flock-wide.</summary>
    public string? Group { get; init; }
}

/// <summary>
/// A review rule someone is thinking of: auto-approve a tree when every version to review is in one of
/// <paramref name="Tiers"/>, it's in one of <paramref name="Ecosystems"/> (all when empty), and none of its
/// versions carries a signal in <paramref name="HoldSignals"/>. Blocked trees are never auto-approved.
/// </summary>
public sealed record ReplayRule(IReadOnlyList<string> Tiers, IReadOnlyList<string>? Ecosystems = null, IReadOnlyList<string>? HoldSignals = null, int Days = 90);

/// <summary>A request the rule would have decided differently from what happened.</summary>
public sealed record ReplayCase(Guid RequestId, string Ecosystem, string Project, string? Tier, DateTimeOffset SubmittedAt, string Outcome, string? DecidedBy, string? Reason, IReadOnlyList<string> Versions);

/// <summary>What the rule would have done with the window's requests, next to what happened.</summary>
/// <param name="Rule">The rule as replayed: tiers, ecosystems and signals normalised.</param>
/// <param name="From">The start of the window.</param>
/// <param name="To">The end of the window: now.</param>
/// <param name="Considered">Requests in the window that needed a decision.</param>
/// <param name="WouldAutoApprove">Requests the rule would have approved without a person.</param>
/// <param name="AgreedWithPeople">Of those, ones a person approved anyway: review time the rule saves.</param>
/// <param name="StillPending">Of those, ones still waiting.</param>
/// <param name="WouldHaveLetIn">Of those, ones a person rejected: what the rule would have let in. Look at these first.</param>
/// <param name="WouldSendToReview">Requests flock approved by policy that the rule would give a person.</param>
/// <param name="AutoApprovedToday">Requests flock's policy actually approved in the window.</param>
/// <param name="ReviewHoursSaved">Hours the agreed requests waited for a person.</param>
/// <param name="Verdict">The result in a sentence.</param>
public sealed record ReplayResult(
    ReplayRule Rule,
    DateTimeOffset From,
    DateTimeOffset To,
    int Considered,
    int WouldAutoApprove,
    int AgreedWithPeople,
    int StillPending,
    IReadOnlyList<ReplayCase> WouldHaveLetIn,
    IReadOnlyList<ReplayCase> WouldSendToReview,
    int AutoApprovedToday,
    double ReviewHoursSaved,
    string Verdict);

/// <summary>One line of the audit trail.</summary>
public sealed record AuditEntry(string Id, string Type, string Source, string Subject, string Actor, string Summary, DateTimeOffset OccurredAt, string CorrelationId, JsonElement Data);

/// <summary>A page of the audit trail, newest first. <c>Next</c> is the <c>before</c> to ask for the next page with.</summary>
public sealed record AuditPage(IReadOnlyList<AuditEntry> Entries, long? Next);

/// <summary>
/// Insights: the dashboard, the rule replay and the audit trail. Built only from the integration events
/// the other modules raise, which it records as they arrive, so it reads no other module's data.
/// </summary>
public interface IInsightsService
{
    Task RecordAsync<TEvent>(CloudEvent<TEvent> envelope, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent;

    /// <summary>The dashboard for the last <paramref name="days"/> days; requests only from <paramref name="group"/>'s projects when it's given.</summary>
    Task<Result<Dashboard>> DashboardAsync(int days, CancellationToken cancellationToken, string? group = null);

    Task<Result<ReplayResult>> ReplayAsync(ReplayRule rule, CancellationToken cancellationToken);

    Task<AuditPage> AuditAsync(AuditFilter filter, int limit, CancellationToken cancellationToken);

    /// <summary>The audit trail as CSV, for a spreadsheet or an auditor.</summary>
    Task<string> AuditCsvAsync(AuditFilter filter, CancellationToken cancellationToken);
}

internal sealed partial class InsightsService(
    IInsightsRepository repository,
    InsightsMetrics metrics,
    ISender sender,
    TimeProvider clock,
    ILogger<InsightsService> logger) : IInsightsService
{
    public const int MaxDays = 365;
    public const int MaxAuditPage = 500;
    public const int MaxAuditExport = 10_000;
    private const string Approved = "Approved";
    private const string Rejected = "Rejected";
    private const string Pending = "Pending";
    private static readonly string[] TierNames = ["Green", "Amber", "Red"];

    private static readonly string[] SafetyTypes =
    [
        PackageVersionsChanged.EventType, UpstreamMissing.EventType, IntegrityMismatch.EventType,
        WatchFailed.EventType, FlockScanned.EventType, FlockCounted.EventType, RiskAccepted.EventType,
    ];

    public async Task RecordAsync<TEvent>(CloudEvent<TEvent> envelope, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        // Delivered at least once: an event is recorded once, whichever replica sees it first.
        if (await repository.HasAsync(envelope.Id, cancellationToken))
        {
            return;
        }

        var line = AuditDescriber.Describe(envelope.Data);
        var at = envelope.Time.ToUnixTimeMilliseconds();
        var entry = new AuditEntryRecord
        {
            EventId = envelope.Id,
            Type = envelope.Type,
            Source = Cut(envelope.Source, 128),
            Subject = Cut(envelope.Subject, 640),
            Actor = Cut(line.Actor, 256),
            Summary = Cut(line.Summary, 2048),
            Data = JsonSerializer.Serialize(envelope.Data, OutboxJson.Options),
            CorrelationId = Cut(envelope.CorrelationId, 128),
            OccurredAt = envelope.Time,
            OccurredAtMs = at,
        };

        RequestFactRecord? request = null;
        List<ItemFactRecord> items = [];
        if (envelope.Data is RequestSubmitted submitted)
        {
            request = new RequestFactRecord
            {
                RequestId = submitted.RequestId,
                Ecosystem = submitted.Ecosystem,
                Project = Cut(submitted.Project, 200),
                RequestedBy = Cut(submitted.RequestedBy, 256),
                SubmittedAtMs = at,
                Tier = submitted.Tier?.ToString(),
                ToReviewCount = submitted.ToReviewCount,
                BlockedCount = submitted.BlockedCount,
                Outcome = Pending,
            };
            items = [.. submitted.Items.Select(i => new ItemFactRecord
            {
                Id = Guid.NewGuid(),
                RequestId = submitted.RequestId,
                Name = Cut(i.Name, 512),
                Version = Cut(i.Version, 128),
                Tier = i.Tier.ToString(),
                Signals = Cut(string.Join(' ', i.Signals), 1024),
                Direct = i.Direct,
            })];
        }

        if (!await repository.AddAsync(entry, request, items, cancellationToken))
        {
            return;
        }

        switch (envelope.Data)
        {
            case TreeApproved approved:
                await repository.DecideAsync(approved.RequestId, Approved, approved.Reviewer, approved.ByPolicy, null, at, cancellationToken);
                break;
            case TreeRejected rejected:
                await repository.DecideAsync(rejected.RequestId, Rejected, rejected.Reviewer, false, Cut(rejected.Reason, 1024), at, cancellationToken);
                break;
        }

        metrics.Observe(envelope.Data);
        LogRecorded(logger, envelope.Type, envelope.Id, line.Actor);
    }

    public async Task<Result<Dashboard>> DashboardAsync(int days, CancellationToken cancellationToken, string? group = null)
    {
        if (days is < 1 or > MaxDays)
        {
            return new Error(InsightsErrors.InvalidWindow, $"Ask for between 1 and {MaxDays} days.");
        }

        HashSet<string>? projects = null;
        if (!string.IsNullOrWhiteSpace(group))
        {
            var inGroup = await sender.SendAsync(new GetGroupProjects(group), cancellationToken);
            if (!inGroup.IsSuccess)
            {
                return inGroup.Error!;
            }

            projects = inGroup.Value!.ToHashSet(StringComparer.Ordinal);
        }

        var to = clock.GetUtcNow();
        var from = to.AddDays(-days);
        var all = await repository.RequestsSinceAsync(from.ToUnixTimeMilliseconds(), cancellationToken);
        IReadOnlyList<RequestFactRecord> requests = projects is null ? all : [.. all.Where(r => projects.Contains(r.Project))];
        var items = await repository.ItemsOfAsync([.. requests.Select(r => r.RequestId)], cancellationToken);
        var safetyEvents = await repository.EventsSinceAsync(from.ToUnixTimeMilliseconds(), SafetyTypes, cancellationToken);

        var totals = Totals(requests);
        var byEcosystem = requests.GroupBy(r => r.Ecosystem, StringComparer.Ordinal)
            .Select(g => new EcosystemTotals(g.Key, g.Count(), g.Count(r => r.Outcome == Approved), g.Count(r => r.Outcome == Rejected), g.Count(r => r.Outcome == Pending), MedianHours(g)))
            .OrderByDescending(e => e.Submitted).ThenBy(e => e.Ecosystem, StringComparer.Ordinal)
            .ToList();
        var tiers = TierNames.ToDictionary(t => t.ToLowerInvariant(), t => items.Count(i => i.Tier == t));
        var signals = items.SelectMany(i => i.Signals.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal))
            .Where(code => !IsReassuring(code))
            .GroupBy(code => code, StringComparer.Ordinal)
            .Select(g => new SignalCount(g.Key, g.Count()))
            .OrderByDescending(s => s.Versions).ThenBy(s => s.Code, StringComparer.Ordinal)
            .Take(8)
            .ToList();
        var safety = Safety(safetyEvents);
        var daily = Enumerable.Range(0, days)
            .Select(d => DateOnly.FromDateTime(from.AddDays(d + 1).UtcDateTime))
            .Select(day => new DayTotals(
                day,
                requests.Count(r => Day(r.SubmittedAtMs) == day),
                requests.Count(r => r.Outcome == Approved && r.DecidedAtMs is { } at && Day(at) == day),
                requests.Count(r => r.Outcome == Rejected && r.DecidedAtMs is { } at && Day(at) == day)))
            .ToList();

        return new Dashboard(days, from, to, totals, byEcosystem, tiers, signals, safety, daily, Highlights(requests, items, byEcosystem, signals, safety)) { Group = projects is null ? null : group };
    }

    public async Task<Result<ReplayResult>> ReplayAsync(ReplayRule rule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Days is < 1 or > MaxDays)
        {
            return new Error(InsightsErrors.InvalidWindow, $"Replay between 1 and {MaxDays} days of history.");
        }

        var tiers = (rule.Tiers ?? []).Select(t => TierNames.FirstOrDefault(n => string.Equals(n, t, StringComparison.OrdinalIgnoreCase))).ToList();
        if (tiers.Count == 0 || tiers.Any(t => t is null))
        {
            return new Error(InsightsErrors.InvalidRule, "Say which tiers the rule auto-approves: green, amber or red.");
        }

        var ecosystems = (rule.Ecosystems ?? []).Select(e => e.Trim().ToLowerInvariant()).Where(e => e.Length > 0).ToHashSet(StringComparer.Ordinal);
        var hold = (rule.HoldSignals ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).ToHashSet(StringComparer.Ordinal);
        var to = clock.GetUtcNow();
        var from = to.AddDays(-rule.Days);
        var requests = await repository.RequestsSinceAsync(from.ToUnixTimeMilliseconds(), cancellationToken);
        var items = (await repository.ItemsOfAsync([.. requests.Select(r => r.RequestId)], cancellationToken))
            .ToLookup(i => i.RequestId);

        var wouldAuto = new List<RequestFactRecord>();
        var wouldReview = new List<RequestFactRecord>();
        foreach (var request in requests)
        {
            var versions = items[request.RequestId].ToList();
            var qualifies = request.BlockedCount == 0
                && versions.Count > 0
                && (ecosystems.Count == 0 || ecosystems.Contains(request.Ecosystem))
                && versions.All(v => tiers.Contains(v.Tier))
                && !versions.Any(v => v.Signals.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(hold.Contains));
            (qualifies ? wouldAuto : wouldReview).Add(request);
        }

        var agreed = wouldAuto.Where(r => r.Outcome == Approved && !r.AutoApproved).ToList();
        var letIn = wouldAuto.Where(r => r.Outcome == Rejected).Select(r => Case(r, items[r.RequestId])).ToList();
        var toReview = wouldReview.Where(r => r.AutoApproved).Select(r => Case(r, items[r.RequestId])).ToList();
        var hoursSaved = Math.Round(agreed.Sum(r => (r.DecidedAtMs!.Value - r.SubmittedAtMs) / 3_600_000d), 1);
        var normalised = rule with { Tiers = [.. tiers.Select(t => t!.ToLowerInvariant())], Ecosystems = [.. ecosystems.Order(StringComparer.Ordinal)], HoldSignals = [.. hold.Order(StringComparer.Ordinal)] };
        var result = new ReplayResult(
            normalised, from, to, requests.Count, wouldAuto.Count, agreed.Count, wouldAuto.Count(r => r.Outcome == Pending),
            letIn, toReview, requests.Count(r => r.AutoApproved), hoursSaved,
            Verdict(requests.Count, wouldAuto.Count, agreed.Count, letIn.Count, toReview.Count, hoursSaved, rule.Days));
        var tierList = string.Join(',', normalised.Tiers);
        LogReplayed(logger, tierList, rule.Days, requests.Count, wouldAuto.Count, letIn.Count);
        return result;
    }

    public async Task<AuditPage> AuditAsync(AuditFilter filter, int limit, CancellationToken cancellationToken)
    {
        limit = Math.Clamp(limit, 1, MaxAuditPage);
        var entries = await repository.AuditAsync(filter, limit, cancellationToken);
        return new AuditPage([.. entries.Select(ToEntry)], entries.Count == limit ? entries[^1].OccurredAtMs : null);
    }

    public async Task<string> AuditCsvAsync(AuditFilter filter, CancellationToken cancellationToken)
    {
        var entries = await repository.AuditAsync(filter, MaxAuditExport, cancellationToken);
        var csv = new StringBuilder("occurred_at,type,actor,subject,summary,correlation_id,event_id\n");
        foreach (var e in entries)
        {
            csv.AppendJoin(',', [
                e.OccurredAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), Csv(e.Type), Csv(e.Actor), Csv(e.Subject), Csv(e.Summary), Csv(e.CorrelationId), Csv(e.EventId)]);
            csv.Append('\n');
        }

        return csv.ToString();
    }

    private static AuditEntry ToEntry(AuditEntryRecord e) =>
        new(e.EventId, e.Type, e.Source, e.Subject, e.Actor, e.Summary, e.OccurredAt, e.CorrelationId, JsonElement.Parse(e.Data));

    private static ReplayCase Case(RequestFactRecord r, IEnumerable<ItemFactRecord> versions) =>
        new(r.RequestId, r.Ecosystem, r.Project, r.Tier?.ToLowerInvariant(), DateTimeOffset.FromUnixTimeMilliseconds(r.SubmittedAtMs), r.Outcome, r.DecidedBy, r.Reason,
            [.. versions.Select(v => $"{v.Name}@{v.Version}").Order(StringComparer.Ordinal)]);

    private static RequestTotals Totals(IReadOnlyList<RequestFactRecord> requests)
    {
        var approved = requests.Count(r => r.Outcome == Approved);
        var auto = requests.Count(r => r.AutoApproved);
        return new RequestTotals(
            requests.Count, approved, auto, requests.Count(r => r.Outcome == Rejected), requests.Count(r => r.Outcome == Pending),
            MedianHours(requests), approved == 0 ? null : Math.Round((double)auto / approved, 3));
    }

    /// <summary>The median time from asking to a person's decision, in hours. Decisions by policy are left out.</summary>
    private static double? MedianHours(IEnumerable<RequestFactRecord> requests)
    {
        var hours = requests.Where(r => r.DecidedAtMs is not null && !r.AutoApproved)
            .Select(r => (r.DecidedAtMs!.Value - r.SubmittedAtMs) / 3_600_000d)
            .Order()
            .ToList();
        if (hours.Count == 0)
        {
            return null;
        }

        var middle = hours.Count / 2;
        return Math.Round(hours.Count % 2 == 1 ? hours[middle] : (hours[middle - 1] + hours[middle]) / 2, 2);
    }

    private static SafetyTotals Safety(IReadOnlyList<AuditEntryRecord> events)
    {
        var quarantined = 0;
        var accepted = 0;
        foreach (var e in events.Where(e => e.Type == PackageVersionsChanged.EventType))
        {
            var changed = JsonSerializer.Deserialize<PackageVersionsChanged>(e.Data, OutboxJson.Options)!;
            var versions = Math.Max(changed.Purls.Count, changed.Names.Count);
            switch (changed.Outcome)
            {
                case "Quarantined":
                    quarantined += versions;
                    break;
                case "RiskAccepted":
                    accepted += versions;
                    break;
            }
        }

        accepted = Math.Max(accepted, events.Count(e => e.Type == RiskAccepted.EventType));
        return new SafetyTotals(
            quarantined,
            accepted,
            events.Count(e => e.Type == UpstreamMissing.EventType),
            events.Count(e => e.Type == IntegrityMismatch.EventType),
            events.Count(e => e.Type == WatchFailed.EventType),
            events.Count(e => e.Type == FlockScanned.EventType),
            events.Count(e => e.Type == FlockCounted.EventType));
    }

    /// <summary>What a busy person should notice, worked out from the numbers rather than charted.</summary>
    private static List<string> Highlights(
        IReadOnlyList<RequestFactRecord> requests, IReadOnlyList<ItemFactRecord> items, List<EcosystemTotals> ecosystems, List<SignalCount> signals, SafetyTotals safety)
    {
        var highlights = new List<string>();
        if (requests.Count == 0)
        {
            highlights.Add("No requests needed a decision in this window.");
            return highlights;
        }

        var greenByPeople = requests.Where(r => r.Tier == "Green" && r.BlockedCount == 0 && r.Outcome != Pending && !r.AutoApproved).ToList();
        if (greenByPeople.Count >= 3)
        {
            var approved = greenByPeople.Count(r => r.Outcome == Approved);
            highlights.Add($"People approved {approved} of {greenByPeople.Count} green trees they decided. Replay auto-approving green to see what it would change.");
        }

        if (ecosystems.Where(e => e.MedianHoursToDecision is not null).MaxBy(e => e.MedianHoursToDecision) is { } slowest && ecosystems.Count > 1)
        {
            highlights.Add($"{slowest.Ecosystem} requests wait longest for a person: {Hours(slowest.MedianHoursToDecision!.Value)} at the median.");
        }

        if (signals.Count > 0)
        {
            highlights.Add($"The signal sending most versions to review is {signals[0].Code} ({signals[0].Versions} of {items.Count}).");
        }

        var pending = requests.Count(r => r.Outcome == Pending);
        if (pending > 0)
        {
            highlights.Add($"{pending} {(pending == 1 ? "request is" : "requests are")} still waiting for a decision.");
        }

        if (safety.LostSheep > 0 || safety.IntegrityMismatches > 0)
        {
            highlights.Add($"{safety.LostSheep} lost sheep left the flock and the gate refused {safety.IntegrityMismatches} changed hashes: flock kept no copies to go stale.");
        }

        return highlights;
    }

    private static string Verdict(int considered, int wouldAuto, int agreed, int letIn, int toReview, double hours, int days)
    {
        if (considered == 0)
        {
            return $"No requests needed a decision in the last {days} days, so the rule has nothing to replay against.";
        }

        var verdict = new StringBuilder().Append(CultureInfo.InvariantCulture, $"Over the last {days} days the rule would have auto-approved {wouldAuto} of {considered} requests");
        verdict.Append(letIn == 0
            ? ", none of which a person rejected"
            : $", including {letIn} a person rejected: read those before turning it on");
        verdict.Append(CultureInfo.InvariantCulture, $". It agrees with people on {agreed}, saving about {Hours(hours)} of waiting");
        if (toReview > 0)
        {
            verdict.Append(CultureInfo.InvariantCulture, $", and would send {toReview} that flock approved by policy to a person");
        }

        return verdict.Append('.').ToString();
    }

    private static string Hours(double hours) => hours < 1
        ? $"{Math.Round(hours * 60)} minutes"
        : hours < 48 ? $"{Math.Round(hours, 1).ToString(CultureInfo.InvariantCulture)} hours" : $"{Math.Round(hours / 24, 1).ToString(CultureInfo.InvariantCulture)} days";

    /// <summary>Signals that point to green on their own, so never the reason a version waited.</summary>
    private static bool IsReassuring(string code) => code is "trusted-scope" or "same-lineage" or "provenance" || code.EndsWith(".accepted", StringComparison.Ordinal);

    private static DateOnly Day(long ms) => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime);

    private static string Cut(string value, int length) => value.Length <= length ? value : value[..length];

    /// <summary>A CSV field, quoted, with formula characters neutralised so a spreadsheet won't run it.</summary>
    private static string Csv(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    [LoggerMessage(EventId = 10001, Level = LogLevel.Debug, Message = "Recorded {EventType} {EventId} by {Actor} in the audit trail")]
    private static partial void LogRecorded(ILogger logger, string eventType, string eventId, string actor);

    [LoggerMessage(EventId = 10002, Level = LogLevel.Information, Message = "Replayed a rule auto-approving {Tiers} over {Days} days: {Considered} requests, {WouldAuto} auto-approved, {LetIn} a person rejected")]
    private static partial void LogReplayed(ILogger logger, string tiers, int days, int considered, int wouldAuto, int letIn);
}
