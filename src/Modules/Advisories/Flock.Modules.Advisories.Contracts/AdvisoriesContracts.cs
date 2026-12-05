using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;

namespace Flock.Modules.Advisories.Contracts;

/// <summary>How bad an advisory says it is. <see cref="Unknown"/> when no source rates it.</summary>
public enum AdvisorySeverity
{
    Unknown,
    Low,
    Moderate,
    High,
    Critical,
}

/// <summary>
/// A published vulnerability or malware report that affects a package version, with what flock
/// knows about its exploitation: listed in CISA's Known Exploited Vulnerabilities catalog, and the
/// FIRST EPSS probability that it is exploited in the next 30 days.
/// </summary>
/// <param name="Id">The OSV id, such as <c>GHSA-35jh-r3h4-6jhm</c> or <c>MAL-2025-1234</c>.</param>
/// <param name="Aliases">Other ids for it, such as its CVE.</param>
/// <param name="Summary">One line on what it is.</param>
/// <param name="Severity">The database's rating, or one worked out from its CVSS v3 vector.</param>
/// <param name="Malicious">The package is malware (an OSV <c>MAL-</c> report), not merely vulnerable.</param>
/// <param name="KnownExploited">One of its CVEs is in CISA's Known Exploited Vulnerabilities catalog.</param>
/// <param name="Epss">The highest EPSS probability (0 to 1) among its CVEs, when FIRST scores one.</param>
/// <param name="FixedIn">Versions that fix it, when the advisory says.</param>
/// <param name="Url">Where to read it in full.</param>
public sealed record Advisory(
    string Id,
    IReadOnlyList<string> Aliases,
    string Summary,
    AdvisorySeverity Severity,
    bool Malicious,
    bool KnownExploited,
    double? Epss,
    IReadOnlyList<string> FixedIn,
    string Url)
{
    /// <summary>An EPSS probability at or above this makes an advisory severe: a 10% chance of exploitation within 30 days.</summary>
    public const double EpssThreshold = 0.1;

    /// <summary>A cyber lead's acceptance of this advisory for this version, while it lasts.</summary>
    public RiskAcceptance? Accepted { get; init; }

    /// <summary>
    /// What inside the version it affects, when the version is a bundle of other packages: for a container
    /// image, the OS or language packages in its layers that Trivy found vulnerable. Empty for a plain package.
    /// </summary>
    public IReadOnlyList<AffectedComponent> Components { get; init; } = [];

    /// <summary>
    /// Severe enough that the version can't join the flock, or stay in it, without a cyber lead's
    /// risk assessment: malware, known exploited, high or critical, or likely to be exploited.
    /// </summary>
    public bool Severe => Malicious || KnownExploited || Severity >= AdvisorySeverity.High || Epss >= EpssThreshold;
}

/// <summary>A package inside a version (such as <c>libssl3</c> in an image) that an advisory affects.</summary>
/// <param name="Name">The package's name, as its own package manager writes it.</param>
/// <param name="InstalledVersion">The version in the image.</param>
/// <param name="FixedVersion">The version that fixes it, when there is one.</param>
/// <param name="Type">Its package manager or OS family, such as <c>alpine</c>, <c>debian</c>, <c>ubuntu</c> or <c>npm</c>.</param>
public sealed record AffectedComponent(string Name, string InstalledVersion, string? FixedVersion, string Type)
{
    public override string ToString() =>
        FixedVersion is null ? $"{Name} {InstalledVersion} (no fix yet)" : $"{Name} {InstalledVersion} (fixed in {FixedVersion})";
}

/// <summary>A cyber lead accepted an advisory's risk for one version until <see cref="Until"/>.</summary>
public sealed record RiskAcceptance(Guid AssessmentId, string By, DateTimeOffset Until);

/// <summary>One package version to check.</summary>
public sealed record AdvisoryQuery(string Name, string Version);

/// <summary>The advisories affecting one version. Empty when none do.</summary>
public sealed record VersionAdvisories(string Name, string Version, IReadOnlyList<Advisory> Advisories);

/// <summary>
/// Asks which advisories affect these versions of one ecosystem. Fails with
/// <see cref="AdvisoryErrors.Unavailable"/> when a source can't answer: no answer is never "no advisories".
/// </summary>
public sealed record FindAdvisories(string Ecosystem, IReadOnlyList<AdvisoryQuery> Versions) : IRequest<Result<IReadOnlyList<VersionAdvisories>>>;

/// <summary>
/// How a version is reached in the projects that asked for it, from least to most exposed. It is a
/// level, not a proof: flock knows how a project depends on a package, not whether its code calls the
/// vulnerable function.
/// </summary>
public enum Reachability
{
    /// <summary>No request says how it's used, such as a version approved before requests recorded it.</summary>
    Unknown,

    /// <summary>Only development or build tooling needs it, so it doesn't ship.</summary>
    DevelopmentOnly,

    /// <summary>It ships, but only because another package depends on it.</summary>
    Transitive,

    /// <summary>A project depends on it itself, and ships it.</summary>
    Direct,
}

/// <summary>What the way out of the sick pen looks like.</summary>
public enum FixKind
{
    /// <summary>No open advisory affects it.</summary>
    NothingToFix,

    /// <summary>A newer version fixes every advisory: move to it.</summary>
    Upgrade,

    /// <summary>An image: rebuild it with fixed packages, or move to a newer digest.</summary>
    Rebuild,

    /// <summary>Malware: no version is safe; take it out.</summary>
    Remove,

    /// <summary>Nothing fixes at least one advisory yet. A cyber lead can assess the risk, or the package can be replaced.</summary>
    NoFixYet,
}

/// <summary>Where the version that fixes things stands in the flock.</summary>
public enum FixStanding
{
    /// <summary>Approved: install it now.</summary>
    InFlock,

    /// <summary>Someone has asked for it; it is waiting for review.</summary>
    Requested,

    /// <summary>Nobody has asked for it yet.</summary>
    NotRequested,

    /// <summary>Quarantined, rejected or gone upstream itself.</summary>
    Blocked,
}

/// <summary>One open advisory on the version, and what fixes it.</summary>
/// <param name="Id">The advisory's id.</param>
/// <param name="Severe">Severe enough to quarantine.</param>
/// <param name="FixedIn">The lowest version above this one that fixes it, if any.</param>
/// <param name="In">For an image, the packages inside it that it affects, such as <c>libssl3 3.0.2 (fixed in 3.0.15)</c>.</param>
public sealed record FixedAdvisory(string Id, bool Severe, string? FixedIn, IReadOnlyList<string> In);

/// <summary>
/// How to get a version out of the sick pen: the change to make, where the fix stands in the flock, and
/// how the version is reached in the projects that use it, so a team knows how urgent it is.
/// </summary>
/// <param name="Purl">The version.</param>
/// <param name="Kind">What kind of fix.</param>
/// <param name="Summary">The next action, in one or two plain sentences.</param>
/// <param name="Command">A command that makes the change, where there is one, such as <c>npm install lodash@4.17.21</c>.</param>
/// <param name="Target">The version to move to, as a package URL, for an upgrade.</param>
/// <param name="Standing">Where <paramref name="Target"/> stands in the flock.</param>
/// <param name="Reachability">How the version is reached in the projects that asked for it.</param>
/// <param name="ReachabilityNote">The same, in a sentence that names the projects.</param>
/// <param name="Projects">The projects that asked for it.</param>
/// <param name="Advisories">The open advisories on it, and what fixes each.</param>
public sealed record FixPath(
    string Purl,
    FixKind Kind,
    string Summary,
    string? Command,
    string? Target,
    FixStanding? Standing,
    Reachability Reachability,
    string ReachabilityNote,
    IReadOnlyList<string> Projects,
    IReadOnlyList<FixedAdvisory> Advisories);

/// <summary>
/// Works out a version's fix path. Fails with <see cref="AdvisoryErrors.Unavailable"/> when the
/// advisories can't be checked, and <see cref="AdvisoryErrors.InvalidPurl"/> for a bad package URL.
/// </summary>
public sealed record GetFixPath(string Purl) : IRequest<Result<FixPath>>;

/// <summary>Stable error codes the Advisories module returns. Documented in <c>docs/errors.md</c>.</summary>
public static class AdvisoryErrors
{
    public const string Unavailable = "advisories.unavailable";
    public const string InvalidPurl = "advisories.invalid-purl";
    public const string InvalidAssessment = "advisories.invalid-assessment";
    public const string UnknownAdvisory = "advisories.unknown-advisory";
    public const string NothingToAssess = "advisories.nothing-to-assess";
    public const string MalwareCantBeAccepted = "advisories.malware";

    /// <summary>The assessment names a draft flock doesn't have, or one drafted for another version.</summary>
    public const string UnknownDraft = "advisories.unknown-draft";
}

/// <summary>The limits a risk assessment keeps to, for anyone drafting one.</summary>
/// <param name="MaxDays">The longest an acceptance may last.</param>
/// <param name="MinRationale">The fewest characters a rationale may have.</param>
public sealed record AssessmentRules(int MaxDays, int MinRationale);

/// <summary>Asks the Advisories module for the limits a risk assessment keeps to.</summary>
public sealed record GetAssessmentRules : IRequest<AssessmentRules>;

/// <summary>
/// A recorded risk assessment of one version, as other modules (and agents, through MCP) see it. A person made it.
/// <c>Live</c> is false once it has run out. <c>DraftedBy</c> names who drafted it when the cyber lead started from a
/// draft (such as an agent), and <c>AsDrafted</c> says whether they recorded it unchanged.
/// </summary>
public sealed record AssessmentSummary(
    Guid Id,
    string Purl,
    IReadOnlyList<string> AdvisoryIds,
    string Rationale,
    string AssessedBy,
    DateTimeOffset At,
    DateTimeOffset ExpiresAt,
    bool Live,
    string? DraftedBy = null,
    bool? AsDrafted = null);

/// <summary>Asks for the risk assessments of one version, newest first.</summary>
public sealed record ListAssessments(string Purl) : IRequest<IReadOnlyList<AssessmentSummary>>;

/// <summary>
/// A cyber lead accepted the risk of advisories on one version until a date. Intake re-checks
/// pending requests holding that version; the Catalogue has already let a quarantined version back in.
/// </summary>
public sealed record RiskAccepted(
    Guid AssessmentId,
    string Ecosystem,
    string Name,
    string Version,
    IReadOnlyList<string> AdvisoryIds,
    DateTimeOffset Until,
    string AssessedBy) : IIntegrationEvent
{
    public static string EventType => "flock.advisories.risk-accepted.v1";

    public string Subject => $"pkg:{Ecosystem}/{Name}@{Version}";

    /// <summary>When the cyber lead started from a drafted assessment, who drafted it, such as "Dana (agent: flock agent)".</summary>
    public string? DraftedBy { get; init; }

    /// <summary>True when recorded exactly as drafted, false when the cyber lead changed it, null when there was no draft.</summary>
    public bool? AsDrafted { get; init; }
}

/// <summary>Someone scanned the whole flock for advisories; severe ones were quarantined at once.</summary>
public sealed record FlockScanned(int Checked, int Affected, int Quarantined, string By) : IIntegrationEvent
{
    public static string EventType => "flock.advisories.flock-scanned.v1";

    public string Subject => "flock";

    /// <summary>Versions the scan found a severe advisory on that no cyber lead had accepted: each should now be quarantined. Null on events from before sprint 12.</summary>
    public int? SevereFound { get; init; }
}

/// <summary>
/// The hourly watch couldn't scan the flock because a feed didn't answer. Raised once when the watch
/// starts failing, not every hour; <see cref="FlockScanned"/> follows once it recovers.
/// </summary>
public sealed record WatchFailed(string Reason, DateTimeOffset Since) : IIntegrationEvent
{
    public static string EventType => "flock.advisories.watch-failed.v1";

    public string Subject => "flock";
}

/// <summary>
/// The watch found a release that fixes a quarantined version: moving to <paramref name="FixPurl"/> clears every open
/// advisory on it. Raised once for each version and fix.
/// </summary>
/// <param name="Purl">The quarantined version.</param>
/// <param name="FixPurl">The version to move to.</param>
/// <param name="Standing">Where the fix stands in the flock: in it, requested, or not yet asked for.</param>
/// <param name="AdvisoryIds">The advisories it fixes.</param>
public sealed record FixAvailable(string Purl, string FixPurl, FixStanding Standing, IReadOnlyList<string> AdvisoryIds) : IIntegrationEvent
{
    public static string EventType => "flock.advisories.fix-available.v1";

    public string Subject => Purl;
}

/// <summary>
/// A scan found an advisory below severe on an approved version: not enough to quarantine it, but its teams should
/// know. Raised once for each advisory and version.
/// </summary>
/// <param name="Purl">The approved version.</param>
/// <param name="AdvisoryId">The advisory.</param>
/// <param name="Severity">How bad it is.</param>
/// <param name="Summary">The advisory's summary.</param>
/// <param name="FixedIn">A version that fixes it, when the advisory names one.</param>
/// <param name="Url">Where to read it.</param>
public sealed record AdvisoryFound(string Purl, string AdvisoryId, AdvisorySeverity Severity, string Summary, string? FixedIn, string Url) : IIntegrationEvent
{
    public static string EventType => "flock.advisories.advisory-found.v1";

    public string Subject => Purl;
}

/// <summary>
/// A cyber lead's risk acceptance runs out within <c>Advisories:ExpiryWarningDays</c>: after it, the version is
/// quarantined again until someone assesses it afresh. Raised once for each assessment.
/// </summary>
/// <param name="AssessmentId">The assessment.</param>
/// <param name="Purl">The version it lets in.</param>
/// <param name="AdvisoryIds">The advisories it accepted.</param>
/// <param name="Until">When it runs out.</param>
/// <param name="AssessedBy">Who accepted the risk.</param>
public sealed record RiskExpiring(Guid AssessmentId, string Purl, IReadOnlyList<string> AdvisoryIds, DateTimeOffset Until, string AssessedBy) : IIntegrationEvent
{
    public static string EventType => "flock.advisories.risk-expiring.v1";

    public string Subject => Purl;
}
