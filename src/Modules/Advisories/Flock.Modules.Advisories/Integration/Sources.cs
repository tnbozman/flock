using Flock.Modules.Advisories.Contracts;

namespace Flock.Modules.Advisories.Integration;

/// <summary>Settings under <c>Advisories</c>. The defaults are the public feeds.</summary>
public sealed class AdvisoriesOptions
{
    public const string Section = "Advisories";

    /// <summary>The OSV API (osv.dev): vulnerabilities and malware reports for open-source packages.</summary>
    public Uri Osv { get; set; } = new("https://api.osv.dev/");

    /// <summary>CISA's Known Exploited Vulnerabilities catalog, as JSON.</summary>
    public Uri KnownExploited { get; set; } = new("https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json");

    /// <summary>FIRST's EPSS API.</summary>
    public Uri Epss { get; set; } = new("https://api.first.org/");

    /// <summary>How long to wait for any one feed before failing closed.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often to fetch the KEV catalog again, so the hourly watch sees a new listing within the hour.</summary>
    public TimeSpan KnownExploitedRefresh { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The oldest KEV copy flock will use when CISA can't be reached. Past this, checks fail closed.</summary>
    public TimeSpan KnownExploitedMaxAge { get; set; } = TimeSpan.FromHours(48);

    /// <summary>Whether the watch scans the flock on its own every <see cref="WatchInterval"/>.</summary>
    public bool Watch { get; set; } = true;

    /// <summary>
    /// How often the watch scans every version in the flock against OSV (malware and critical
    /// advisories), KEV and EPSS, quarantining severe ones at once.
    /// </summary>
    public TimeSpan WatchInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The longest a cyber lead's risk assessment may last, in days.</summary>
    public int MaxAssessmentDays { get; set; } = 180;

    /// <summary>How many days before a risk acceptance runs out cyber leads are told (<c>risk-expiring</c>).</summary>
    public int ExpiryWarningDays { get; set; } = 14;

    /// <summary>How often flock looks for risk acceptances about to run out.</summary>
    public TimeSpan ExpiryCheckInterval { get; set; } = TimeSpan.FromDays(1);

    /// <summary>How container images are scanned: with Trivy, as OSV has no records for images.</summary>
    public TrivyOptions Trivy { get; } = new();
}

/// <summary>
/// Settings under <c>Advisories:Trivy</c>. flock runs the <c>trivy</c> command against the image upstream
/// (its layers are read straight from the registry and never kept), or, with <see cref="ReportServer"/>,
/// asks a service that has already scanned the image for its Trivy report.
/// </summary>
public sealed class TrivyOptions
{
    /// <summary>The Trivy command. flock's container image ships Trivy 0.76.2 at <c>/usr/local/bin/trivy</c>.</summary>
    public string Command { get; set; } = "trivy";

    /// <summary>A Trivy server (<c>trivy server</c>) to scan with, so the vulnerability database is kept in one place.</summary>
    public Uri? Server { get; set; }

    /// <summary>
    /// Instead of running Trivy, fetch its JSON report from <c>{ReportServer}{name}@{digest}</c>, for teams
    /// that already scan images elsewhere. The journey tests use it to serve made-up reports.
    /// </summary>
    public Uri? ReportServer { get; set; }

    /// <summary>How long one image's scan may take before the check fails closed.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How many images are scanned at once.</summary>
    public int Concurrency { get; set; } = 2;
}

/// <summary>A feed couldn't give a usable answer. Checks fail closed on it.</summary>
public sealed class AdvisorySourceException : Exception
{
    public AdvisorySourceException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    public AdvisorySourceException()
        : this("An advisory feed failed.")
    {
    }

    public AdvisorySourceException(string message)
        : this(message, null)
    {
    }
}

/// <summary>A vulnerability as the database describes it, before flock adds exploitation data.</summary>
public sealed record Vulnerability(
    string Id,
    IReadOnlyList<string> Aliases,
    string Summary,
    AdvisorySeverity Severity,
    IReadOnlyList<string> FixedIn)
{
    /// <summary>Where to read it in full, when the source says; otherwise its OSV page.</summary>
    public string? Url { get; init; }

    /// <summary>For an image, the packages inside it that it affects.</summary>
    public IReadOnlyList<AffectedComponent> Components { get; init; } = [];

    public bool Malicious => Id.StartsWith("MAL-", StringComparison.Ordinal);

    public IEnumerable<string> Cves =>
        Aliases.Prepend(Id).Where(a => a.StartsWith("CVE-", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal);
}

/// <summary>Which published vulnerabilities affect package versions (OSV).</summary>
public interface IVulnerabilityDatabase
{
    /// <exception cref="AdvisorySourceException">The database failed or couldn't be understood.</exception>
    Task<IReadOnlyDictionary<AdvisoryQuery, IReadOnlyList<Vulnerability>>> QueryAsync(
        string ecosystem, IReadOnlyList<AdvisoryQuery> versions, CancellationToken cancellationToken);
}

/// <summary>Which CVEs are known to be exploited in the wild (CISA KEV).</summary>
public interface IKnownExploitedCatalog
{
    /// <exception cref="AdvisorySourceException">No copy of the catalog recent enough to trust.</exception>
    Task<IReadOnlySet<string>> ListedAsync(IEnumerable<string> cves, CancellationToken cancellationToken);
}

/// <summary>How likely CVEs are to be exploited in the next 30 days (FIRST EPSS).</summary>
public interface IExploitPrediction
{
    /// <exception cref="AdvisorySourceException">The API failed or couldn't be understood.</exception>
    Task<IReadOnlyDictionary<string, double>> ScoreAsync(IReadOnlyCollection<string> cves, CancellationToken cancellationToken);
}
