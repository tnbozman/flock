using System.Globalization;
using System.Text.Json.Nodes;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Integration;

namespace Flock.Modules.Assurance.Services;

/// <summary>How a check came out. Stable strings: collectors map them.</summary>
public static class Outcomes
{
    public const string Pass = "pass";
    public const string Fail = "fail";

    /// <summary>flock can't see it; a person attests to it outside flock.</summary>
    public const string Manual = "manual";
}

/// <summary>The checks flock evaluates every day, by id. Ids are stable; a new check gets a new id.</summary>
public static class CheckIds
{
    public const string DecisionForEveryDownload = "supplychain.gate.decision_for_every_download";
    public const string HashVerified = "supplychain.gate.hash_verified";
    public const string PolicyMatchesProfile = "supplychain.policy.matches_profile";
    public const string PolicyChangesApproved = "supplychain.policy.changes_approved";
    public const string SeparationOfDuties = "supplychain.review.separation_of_duties";
    public const string WithinSla = "supplychain.review.within_sla";
    public const string WatchCurrent = "supplychain.advisories.watch_current";
    public const string SevereQuarantined = "supplychain.advisories.severe_quarantined";
    public const string AcceptancesCurrent = "supplychain.risk.acceptances_current";
    public const string LostSheepRemoved = "supplychain.upstream.lost_sheep_removed";
    public const string LeaversRemoved = "supplychain.access.leavers_removed";
    public const string BypassBlocked = "supplychain.egress.bypass_blocked";

    public static readonly IReadOnlyList<string> All =
    [
        DecisionForEveryDownload, HashVerified, PolicyMatchesProfile, PolicyChangesApproved, SeparationOfDuties, WithinSla,
        WatchCurrent, SevereQuarantined, AcceptancesCurrent, LostSheepRemoved, LeaversRemoved, BypassBlocked,
    ];
}

/// <summary>One check's result: its outcome, a one-line observation, and the counts behind it. Counts never name anyone.</summary>
public sealed record CheckResult(string Id, string Outcome, string Observation, IReadOnlyDictionary<string, long> Counts);

/// <summary>What a day's evidence covers: all of flock, or the projects of a group or one project.</summary>
/// <param name="Kind"><c>enterprise</c>, <c>group</c> or <c>project</c>.</param>
/// <param name="Key">The group key or project name.</param>
/// <param name="Projects">The projects counted, for a group or project scope.</param>
public sealed record EvidenceScope(string Kind, string? Key, IReadOnlySet<string>? Projects)
{
    public static readonly EvidenceScope Enterprise = new("enterprise", null, null);

    /// <summary>Whether a fact counts in this scope: flock-wide facts always do; others when they concern one of its projects.</summary>
    public bool Includes(EvidenceFactRecord fact) =>
        Projects is null || FactKinds.PlatformWide.Contains(fact.Kind) || EvidenceRecorder.FactProjects(fact).Any(Projects.Contains);
}

/// <summary>Everything one evaluation needs. Times are Unix milliseconds.</summary>
/// <param name="Date">The UTC day.</param>
/// <param name="StartMs">When it began.</param>
/// <param name="EndMs">When it ended, or now for today.</param>
/// <param name="AsOfMs">When the evaluation runs (a change still within its grace period then is awaiting approval, not unapproved).</param>
/// <param name="Facts">The day's facts, already in scope.</param>
/// <param name="PolicyHistory">Every review policy change and observation before <paramref name="AsOfMs"/>, oldest first.</param>
/// <param name="Profiles">Every risk profile approved before <paramref name="AsOfMs"/>, oldest first.</param>
/// <param name="Leavers">Everyone deprovisioned before the day ended, oldest first.</param>
/// <param name="Submissions">Request submissions by request id, wherever they fell.</param>
/// <param name="StillInFlock">Package URLs that went missing upstream but are still approved in the Catalogue.</param>
public sealed record EvaluationInput(
    DateOnly Date,
    long StartMs,
    long EndMs,
    long AsOfMs,
    IReadOnlyList<EvidenceFactRecord> Facts,
    IReadOnlyList<EvidenceFactRecord> PolicyHistory,
    IReadOnlyList<RiskProfileRecord> Profiles,
    IReadOnlyList<EvidenceFactRecord> Leavers,
    IReadOnlyDictionary<string, EvidenceFactRecord> Submissions,
    IReadOnlySet<string> StillInFlock);

/// <summary>A day's checks, the day's counts, and the policy and risk profile in force when it ended.</summary>
public sealed record Evaluation(IReadOnlyList<CheckResult> Checks, IReadOnlyDictionary<string, long> Counts, string? PolicySha256, string? ProfileSha256);

/// <summary>
/// Turns a day's facts into the twelve platform checks. Pure: the same facts give the same result, which is
/// what lets a sealed day be re-derived and compared.
/// </summary>
public static class CheckEvaluator
{
    private const long Hour = 3_600_000;

    public static Evaluation Evaluate(EvaluationInput input, AssuranceOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        var (policy, profile) = InForceAt(input.PolicyHistory, input.Profiles, input.EndMs);
        var checks = new List<CheckResult>
        {
            DecisionForEveryDownload(input),
            HashVerified(input),
            PolicyMatchesProfile(input, options),
            PolicyChangesApproved(input, options),
            SeparationOfDuties(input),
            WithinSla(input, options),
            WatchCurrent(input),
            SevereQuarantined(input),
            AcceptancesCurrent(input, options),
            LostSheepRemoved(input),
            LeaversRemoved(input),
            new(CheckIds.BypassBlocked, Outcomes.Manual,
                "flock can't see installs that go around it. Attest that registry egress is forced through flock (docs/egress-lockdown.md).", Empty),
        };
        return new Evaluation(checks, Counts(input), policy, profile);
    }

    private static CheckResult DecisionForEveryDownload(EvaluationInput input)
    {
        var admitted = Of(input, FactKinds.VersionsChanged).Where(f => Outcome(f) is "Approved" or "RiskAccepted").ToList();
        var undecided = admitted.Count(f => string.IsNullOrWhiteSpace(f.Actor) || (Outcome(f) == "Approved" && Str(f, "requestId") is null));
        var versions = admitted.Sum(f => Int(f, "versions"));
        return undecided == 0
            ? new(CheckIds.DecisionForEveryDownload, Outcomes.Pass,
                $"{Plural(versions, "version")} joined the flock, each through a recorded decision; the gate serves nothing else and denies by default.",
                Counts(("versionsAdmitted", versions), ("undecided", 0)))
            : new(CheckIds.DecisionForEveryDownload, Outcomes.Fail,
                $"{Plural(undecided, "change")} let versions into the flock without a recorded request decision.",
                Counts(("versionsAdmitted", versions), ("undecided", undecided)));
    }

    private static CheckResult HashVerified(EvaluationInput input)
    {
        var mismatches = Of(input, FactKinds.IntegrityMismatch).ToList();
        return mismatches.Count == 0
            ? new(CheckIds.HashVerified, Outcomes.Pass, "Every download matched the hash recorded when it was approved.", Counts(("mismatches", 0)))
            : new(CheckIds.HashVerified, Outcomes.Fail,
                $"Upstream served different bytes for {Plural(mismatches.Select(f => f.Subject).Distinct(StringComparer.Ordinal).Count(), "approved version")}; the gate refused {Plural(mismatches.Count, "time")}. Investigate possible tampering.",
                Counts(("mismatches", mismatches.Count), ("versions", mismatches.Select(f => f.Subject).Distinct(StringComparer.Ordinal).Count())));
    }

    private static CheckResult PolicyMatchesProfile(EvaluationInput input, AssuranceOptions options)
    {
        var grace = options.DriftGraceHours * Hour;
        var (_, profileAtEnd) = InForceAt(input.PolicyHistory, input.Profiles, input.EndMs);
        if (profileAtEnd is null)
        {
            return new(CheckIds.PolicyMatchesProfile, Outcomes.Fail, "No risk profile has been approved. A cyber lead approves the review policy as the risk profile.", Counts(("driftMinutes", 0)));
        }

        var longest = Drifts(input).Select(d => Math.Min(d.End, input.EndMs) - d.Start).DefaultIfEmpty(0).Max();
        return longest > grace
            ? new(CheckIds.PolicyMatchesProfile, Outcomes.Fail,
                $"The review policy differed from the approved risk profile for {Hours(longest)}, longer than the {options.DriftGraceHours} hours allowed for approval.",
                Counts(("driftMinutes", longest / 60_000)))
            : new(CheckIds.PolicyMatchesProfile, Outcomes.Pass,
                longest == 0 ? "The review policy matched the approved risk profile all day." : $"The review policy matched the approved risk profile, apart from {Hours(longest)} while a change awaited approval.",
                Counts(("driftMinutes", longest / 60_000)));
    }

    /// <summary>Spans where the policy in force differed from the approved risk profile (or none was approved), overlapping the day.</summary>
    private static IEnumerable<(long Start, long End)> Drifts(EvaluationInput input)
    {
        var points = input.PolicyHistory.Select(f => f.OccurredAtMs).Concat(input.Profiles.Select(p => p.ApprovedAtMs)).Append(input.EndMs).Distinct().Order().ToList();
        long? start = null;
        foreach (var at in points)
        {
            var (policy, profile) = InForceAt(input.PolicyHistory, input.Profiles, at);
            var drifting = policy is not null && policy != profile && at < input.EndMs;
            if (drifting && start is null)
            {
                start = at;
            }
            else if (!drifting && start is { } from)
            {
                if (at > input.StartMs)
                {
                    yield return (from, at);
                }

                start = null;
            }
        }
    }

    private static CheckResult PolicyChangesApproved(EvaluationInput input, AssuranceOptions options)
    {
        var grace = options.DriftGraceHours * Hour;
        var changes = Of(input, FactKinds.PolicyChanged).ToList();
        int approved = 0, awaiting = 0, selfApproved = 0, unapproved = 0;
        foreach (var change in changes)
        {
            var approvals = input.Profiles.Where(p => p.ApprovedAtMs >= change.OccurredAtMs && p.ApprovedAtMs <= change.OccurredAtMs + grace).ToList();
            if (approvals.Any(p => !Same(p.ApprovedByName, change.Actor)))
            {
                approved++;
            }
            else if (approvals.Count > 0)
            {
                selfApproved++;
            }
            else if (input.AsOfMs < change.OccurredAtMs + grace)
            {
                awaiting++;
            }
            else
            {
                unapproved++;
            }
        }

        var counts = Counts(("changes", changes.Count), ("approved", approved), ("awaiting", awaiting), ("selfApproved", selfApproved), ("unapproved", unapproved));
        if (changes.Count == 0)
        {
            return new(CheckIds.PolicyChangesApproved, Outcomes.Pass, "Nobody changed the review policy.", counts);
        }

        return selfApproved + unapproved == 0
            ? new(CheckIds.PolicyChangesApproved, Outcomes.Pass,
                $"{Plural(changes.Count, "review policy change")}: {approved} approved as the risk profile by a cyber lead other than the admin who made it" + (awaiting > 0 ? $", {awaiting} awaiting approval." : "."), counts)
            : new(CheckIds.PolicyChangesApproved, Outcomes.Fail,
                $"{Plural(selfApproved + unapproved, "review policy change")} weren't approved by someone else within {options.DriftGraceHours} hours ({selfApproved} approved by the person who made them).", counts);
    }

    private static CheckResult SeparationOfDuties(EvaluationInput input)
    {
        var decided = Of(input, FactKinds.TreeApproved).Where(f => !Bool(f, "byPolicy")).ToList();
        var self = decided.Count(f => input.Submissions.TryGetValue(f.Subject, out var submitted) && Same(submitted.Actor, f.Actor));
        var counts = Counts(("approvals", decided.Count), ("selfApproved", self));
        return self == 0
            ? new(CheckIds.SeparationOfDuties, Outcomes.Pass, $"{Plural(decided.Count, "tree")} approved by people, none by the person who asked for it.", counts)
            : new(CheckIds.SeparationOfDuties, Outcomes.Fail, $"{Plural(self, "tree")} approved by the person who asked for it.", counts);
    }

    private static CheckResult WithinSla(EvaluationInput input, AssuranceOptions options)
    {
        var waits = Of(input, FactKinds.TreeApproved).Where(f => !Bool(f, "byPolicy"))
            .Concat(Of(input, FactKinds.TreeRejected))
            .Where(f => input.Submissions.ContainsKey(f.Subject))
            .Select(f => f.OccurredAtMs - input.Submissions[f.Subject].OccurredAtMs)
            .Order()
            .ToList();
        if (waits.Count == 0)
        {
            return new(CheckIds.WithinSla, Outcomes.Pass, "No requests were decided by people.", Counts(("decisions", 0), ("medianMinutes", 0), ("p95Minutes", 0)));
        }

        var median = Percentile(waits, 50);
        var p95 = Percentile(waits, 95);
        var counts = Counts(("decisions", waits.Count), ("medianMinutes", median / 60_000), ("p95Minutes", p95 / 60_000));
        var within = median <= options.ReviewSla.MedianHours * Hour && p95 <= options.ReviewSla.P95Hours * Hour;
        return new(CheckIds.WithinSla, within ? Outcomes.Pass : Outcomes.Fail,
            $"{Plural(waits.Count, "decision")}: median wait {Hours(median)}, 95th percentile {Hours(p95)} (allowed {options.ReviewSla.MedianHours} and {options.ReviewSla.P95Hours} hours).",
            counts);
    }

    private static CheckResult WatchCurrent(EvaluationInput input)
    {
        var scans = Of(input, FactKinds.FlockScanned).Count();
        var failures = Of(input, FactKinds.WatchFailed).Count();
        var counts = Counts(("scans", scans), ("failures", failures));
        if (failures > 0)
        {
            return new(CheckIds.WatchCurrent, Outcomes.Fail, $"The advisory watch failed {Plural(failures, "time")}: a feed didn't answer.", counts);
        }

        return scans > 0
            ? new(CheckIds.WatchCurrent, Outcomes.Pass, $"The flock was scanned for advisories {Plural(scans, "time")}, with no failures.", counts)
            : new(CheckIds.WatchCurrent, Outcomes.Fail, "The flock wasn't scanned for advisories.", counts);
    }

    private static CheckResult SevereQuarantined(EvaluationInput input)
    {
        var scans = Of(input, FactKinds.FlockScanned).Where(f => IntOrNull(f, "severeFound") is not null).ToList();
        var found = scans.Sum(f => Int(f, "severeFound"));
        var quarantined = scans.Sum(f => Int(f, "quarantined"));
        var short_ = scans.Count(f => Int(f, "quarantined") < Int(f, "severeFound"));
        var counts = Counts(("severeFound", found), ("quarantined", quarantined), ("scansShort", short_));
        return short_ == 0
            ? new(CheckIds.SevereQuarantined, Outcomes.Pass,
                found == 0 ? "No scan found a severe advisory on an approved version." : $"Every one of {Plural(found, "version")} with a severe advisory was quarantined in the scan that found it.", counts)
            : new(CheckIds.SevereQuarantined, Outcomes.Fail, $"{Plural(short_, "scan")} found severe advisories it didn't quarantine.", counts);
    }

    private static CheckResult AcceptancesCurrent(EvaluationInput input, AssuranceOptions options)
    {
        var accepted = Of(input, FactKinds.RiskAccepted).ToList();
        var tooLong = accepted.Count(f => Long(f, "untilMs") - f.OccurredAtMs > options.MaxAcceptanceDays * 24 * Hour);
        var counts = Counts(("accepted", accepted.Count), ("tooLong", tooLong));
        return tooLong == 0
            ? new(CheckIds.AcceptancesCurrent, Outcomes.Pass,
                $"{Plural(accepted.Count, "risk acceptance")} recorded, none longer than {options.MaxAcceptanceDays} days; expired acceptances stop counting when they expire.", counts)
            : new(CheckIds.AcceptancesCurrent, Outcomes.Fail, $"{Plural(tooLong, "risk acceptance")} longer than the {options.MaxAcceptanceDays} days the risk profile allows.", counts);
    }

    private static CheckResult LostSheepRemoved(EvaluationInput input)
    {
        var lost = Of(input, FactKinds.UpstreamMissing).Select(f => f.Subject).Distinct(StringComparer.Ordinal).ToList();
        var remaining = lost.Count(input.StillInFlock.Contains);
        var counts = Counts(("lost", lost.Count), ("stillInFlock", remaining));
        return remaining == 0
            ? new(CheckIds.LostSheepRemoved, Outcomes.Pass, $"{Plural(lost.Count, "version")} went missing upstream, and each left the flock.", counts)
            : new(CheckIds.LostSheepRemoved, Outcomes.Fail, $"{Plural(remaining, "version")} missing upstream {(remaining == 1 ? "is" : "are")} still approved.", counts);
    }

    private static CheckResult LeaversRemoved(EvaluationInput input)
    {
        var leftToday = input.Leavers.Count(f => f.OccurredAtMs >= input.StartMs);
        var acts = input.Facts.Where(f => f.Kind is FactKinds.TreeApproved or FactKinds.TreeRejected or FactKinds.RiskAccepted or FactKinds.PolicyChanged or FactKinds.RequestSubmitted)
            .Where(f => !(f.Kind == FactKinds.TreeApproved && Bool(f, "byPolicy")));
        var after = acts.Count(a => input.Leavers.Any(l => Same(l.Actor, a.Actor) && a.OccurredAtMs > l.OccurredAtMs));
        var counts = Counts(("deprovisioned", leftToday), ("actedAfterLeaving", after));
        return after == 0
            ? new(CheckIds.LeaversRemoved, Outcomes.Pass, $"{Plural(leftToday, "person")} deprovisioned, losing their flock roles and tokens at once; nobody acted in flock after leaving.", counts)
            : new(CheckIds.LeaversRemoved, Outcomes.Fail, $"{Plural(after, "action")} in flock by someone already deprovisioned.", counts);
    }

    private static Dictionary<string, long> Counts(EvaluationInput input)
    {
        var changes = Of(input, FactKinds.VersionsChanged).ToList();
        int Versions(string outcome) => changes.Where(f => Outcome(f) == outcome).Sum(f => Int(f, "versions"));
        var approved = Of(input, FactKinds.TreeApproved).ToList();
        return Counts(
            ("requestsSubmitted", Of(input, FactKinds.RequestSubmitted).Count()),
            ("treesApprovedByPeople", approved.Count(f => !Bool(f, "byPolicy"))),
            ("treesApprovedByPolicy", approved.Count(f => Bool(f, "byPolicy"))),
            ("treesRejected", Of(input, FactKinds.TreeRejected).Count()),
            ("versionsApproved", Versions("Approved")),
            ("versionsQuarantined", Versions("Quarantined")),
            ("versionsLost", Versions("MissingUpstream")),
            ("risksAccepted", Of(input, FactKinds.RiskAccepted).Count()),
            ("integrityMismatches", Of(input, FactKinds.IntegrityMismatch).Count()),
            ("scans", Of(input, FactKinds.FlockScanned).Count()),
            ("headCounts", Of(input, FactKinds.FlockCounted).Count()),
            ("policyChanges", Of(input, FactKinds.PolicyChanged).Count()),
            ("deprovisioned", input.Leavers.Count(f => f.OccurredAtMs >= input.StartMs)));
    }

    /// <summary>The policy and the risk profile in force at <paramref name="atMs"/>, by hash.</summary>
    internal static (string? Policy, string? Profile) InForceAt(IReadOnlyList<EvidenceFactRecord> policies, IReadOnlyList<RiskProfileRecord> profiles, long atMs) =>
        (policies.LastOrDefault(f => f.OccurredAtMs <= atMs) is { } p ? RiskProfileService.Sha(p) : null,
         profiles.LastOrDefault(p => p.ApprovedAtMs <= atMs)?.Sha256);

    private static IEnumerable<EvidenceFactRecord> Of(EvaluationInput input, string kind) => input.Facts.Where(f => f.Kind == kind);

    private static long Percentile(List<long> sorted, int percent) => sorted[Math.Max(0, (int)Math.Ceiling(percent / 100.0 * sorted.Count) - 1)];

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? Outcome(EvidenceFactRecord f) => Str(f, "outcome");

    private static string? Str(EvidenceFactRecord f, string name) => JsonNode.Parse(f.Data)?[name]?.GetValue<string>();

    private static bool Bool(EvidenceFactRecord f, string name) => JsonNode.Parse(f.Data)?[name]?.GetValue<bool>() ?? false;

    private static long? LongOrNull(EvidenceFactRecord f, string name) => JsonNode.Parse(f.Data)?[name]?.GetValue<long>();

    private static long Long(EvidenceFactRecord f, string name) => LongOrNull(f, name) ?? 0;

    private static int? IntOrNull(EvidenceFactRecord f, string name) => (int?)LongOrNull(f, name);

    private static int Int(EvidenceFactRecord f, string name) => IntOrNull(f, name) ?? 0;

    private static string Hours(long ms) => ms < Hour
        ? $"{ms / 60_000} minutes"
        : string.Create(CultureInfo.InvariantCulture, $"{ms / (double)Hour:0.#} hours");

    private static string Plural(long count, string noun) => count == 1 ? $"1 {noun}" : noun == "person" ? $"{count} people" : $"{count} {noun}s";

    private static readonly IReadOnlyDictionary<string, long> Empty = new Dictionary<string, long>();

    private static Dictionary<string, long> Counts(params (string Name, long Value)[] values) =>
        values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);
}
