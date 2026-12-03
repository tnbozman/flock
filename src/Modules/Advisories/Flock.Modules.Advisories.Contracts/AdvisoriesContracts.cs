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
    /// Severe enough that the version can't join the flock, or stay in it, without a cyber lead's
    /// risk assessment: malware, known exploited, high or critical, or likely to be exploited.
    /// </summary>
    public bool Severe => Malicious || KnownExploited || Severity >= AdvisorySeverity.High || Epss >= EpssThreshold;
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

/// <summary>Stable error codes the Advisories module returns. Documented in <c>docs/errors.md</c>.</summary>
public static class AdvisoryErrors
{
    public const string Unavailable = "advisories.unavailable";
    public const string InvalidPurl = "advisories.invalid-purl";
    public const string InvalidAssessment = "advisories.invalid-assessment";
    public const string UnknownAdvisory = "advisories.unknown-advisory";
    public const string NothingToAssess = "advisories.nothing-to-assess";
    public const string MalwareCantBeAccepted = "advisories.malware";
}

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
}

/// <summary>Someone scanned the whole flock for advisories; severe ones were quarantined at once.</summary>
public sealed record FlockScanned(int Checked, int Affected, int Quarantined, string By) : IIntegrationEvent
{
    public static string EventType => "flock.advisories.flock-scanned.v1";

    public string Subject => "flock";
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
