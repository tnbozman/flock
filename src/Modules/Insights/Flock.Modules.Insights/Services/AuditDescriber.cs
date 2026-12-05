using System.Globalization;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Agents.Contracts;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;

namespace Flock.Modules.Insights.Services;

/// <summary>Who caused an event, and what it means in a sentence, for the audit trail.</summary>
public sealed record AuditLine(string Actor, string Summary);

/// <summary>Puts every integration event into words. An event it doesn't know still gets a line.</summary>
public static class AuditDescriber
{
    public const string Provisioning = "SCIM provisioning";

    public static AuditLine Describe(IIntegrationEvent data) => data switch
    {
        UserRegistered e => new(e.DisplayName, $"{e.DisplayName} signed in to flock for the first time, through {e.Provider}."),
        TeamProvisioned e => new(Provisioning, $"Team {e.Name} was provisioned."),
        TeamRemoved e => new(Provisioning, $"Team {e.Name} was removed; {Plural(e.TokensRevoked, "token")} revoked."),
        PersonDeprovisioned e => new(Provisioning, $"{e.Name} was deprovisioned: roles and teams gone, {Plural(e.TokensRevoked, "token")} revoked."),
        RequestSubmitted e => new(e.RequestedBy, $"{e.RequestedBy} asked for {Plural(e.ToReviewCount, $"new {e.Ecosystem} version")} for {e.Project}" +
            (e.Tier is { } tier ? $" ({tier.ToString().ToLowerInvariant()} tier)." : ".")),
        RequestReassessed e => new("flock", $"A pending {e.Ecosystem} request was checked again: " +
            (e.Tier is { } tier ? $"now {tier.ToString().ToLowerInvariant()}" : "nothing left to review") + $", {e.NeedsAssessmentCount} awaiting assessment."),
        TreeApproved e => new(e.Reviewer, $"{e.Reviewer} approved a {e.Ecosystem} tree: {Plural(e.ApprovedCount, "version")} joined the flock."),
        TreeRejected e => new(e.Reviewer, $"{e.Reviewer} rejected a {e.Ecosystem} tree: {e.Reason}" + (e.Alternative is { } alt ? $" Use {alt} instead." : string.Empty)),
        ReviewPolicyChanged e => new(e.ChangedBy, $"{e.ChangedBy} set the review policy {e.Setting} to {e.Value}."),
        RiskAccepted e => new(e.AssessedBy, $"{e.AssessedBy} accepted the risk of {string.Join(", ", e.AdvisoryIds)} on {e.Subject} until {e.Until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            + (e.DraftedBy is { } drafter ? $", starting from {drafter}'s draft{(e.AsDrafted == true ? " unchanged" : ", which they changed")}." : ".")),
        FlockScanned e => new(e.By, $"{e.By} scanned {Plural(e.Checked, "version")} for advisories: {e.Affected} affected, {e.Quarantined} quarantined."),
        WatchFailed e => new("the hourly watch", $"The hourly watch is failing: {e.Reason}"),
        PackageVersionsChanged e => new(e.DecidedBy, $"{Outcome(e.Outcome)}: {string.Join(", ", e.Purls.Count > 0 ? e.Purls : e.Names.Select(n => $"{e.Ecosystem}/{n}"))}."),
        UpstreamMissing e => new(e.NoticedBy, $"{e.Purl} is gone upstream: a lost sheep, leaving the flock."),
        FixAvailable e => new("the hourly watch", $"{e.FixPurl} fixes quarantined {e.Purl} ({string.Join(", ", e.AdvisoryIds)})."),
        AdvisoryFound e => new("the hourly watch", $"{e.AdvisoryId} ({e.Severity.ToString().ToLowerInvariant()}, below severe) affects approved {e.Purl}; it still installs."),
        RiskExpiring e => new("flock", $"{e.AssessedBy}'s acceptance of {string.Join(", ", e.AdvisoryIds)} on {e.Purl} runs out {e.Until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}."),
        NoteAdded e => new(e.AgentName is { } agent ? $"agent {agent} for {e.AuthorName}" : e.AuthorName,
            $"{(e.AgentName is { } by ? $"Agent {by}, for {e.AuthorName}," : e.AuthorName)} added {(e.Draft ? "a draft risk assessment (a cyber lead decides)" : "a note")} to {(e.RequestId is { } request ? $"request {request}" : e.Purl)}" + (e.Evidence.Count > 0 ? $", citing {string.Join(", ", e.Evidence)}." : ".")),
        VersionDeprecated e => new("the head count", $"{e.Purl} was deprecated upstream (\"{e.Message}\"). It's still served; applications that ship it are flagged."),
        IntegrityMismatch e => new("the gate", $"{e.Purl} no longer matches the hash approved for it ({e.Where}); the gate refused it."),
        FlockCounted e => new(e.By, $"Head count: {Plural(e.Checked, "version")} looked for upstream, {e.Lost} lost, {e.Changed} changed, {e.Unreachable} unreachable."),
        GroupChanged e => new(e.ChangedBy, $"{e.ChangedBy} {e.Change} the {e.Kind.ToString().ToLowerInvariant()} {e.Name} ({e.Key})" + (e.Change == "updated" && e.Changes.Count > 0 ? $": {string.Join("; ", e.Changes)}." : ".")),
        RiskProfileApproved e => new(e.ApprovedBy, $"{e.ApprovedBy} approved the review policy in force as the risk profile (sha256 {e.Sha256[..12]})."),
        DaySealed e => new("flock", $"Evidence for {e.Date} was sealed and signed: {e.Passed} checks passed, {e.Failed} failed" + (e.Failed > 0 ? $" ({string.Join(", ", e.FailedChecks)})." : ".")),
        ReleaseRecorded e => new(e.RecordedBy, $"{e.RecordedBy} recorded release {e.Version} of {e.Key} in {e.Environment}: {Plural(e.Components, "component")}."),
        ApplicationExposureChanged e => new("flock", $"{e.Name} ({e.Key}) exposure changed: {Plural(e.Overdue, "overdue fix", "overdue fixes")}, {e.Unaccepted} vulnerabilities with no fix or acceptance"
            + (e.NewlyOverdue.Count > 0 ? $"; newly overdue: {string.Join(", ", e.NewlyOverdue)}" : string.Empty)
            + (e.Closed > 0 ? $"; {Plural(e.Closed, "finding")} closed." : ".")),
        _ => new("flock", $"{data.GetType().Name} about {data.Subject}."),
    };

    private static string Outcome(string outcome) => outcome switch
    {
        "Approved" => "Joined the flock",
        "Rejected" => "Turned away",
        "Quarantined" => "Quarantined",
        "RiskAccepted" => "Let back in on an accepted risk",
        "MissingUpstream" => "Left the flock, gone upstream",
        _ => outcome,
    };

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    private static string Plural(int count, string noun, string nouns) => count == 1 ? $"1 {noun}" : $"{count} {nouns}";
}
