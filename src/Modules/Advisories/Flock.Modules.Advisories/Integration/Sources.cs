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
