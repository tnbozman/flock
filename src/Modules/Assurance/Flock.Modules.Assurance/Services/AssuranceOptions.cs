namespace Flock.Modules.Assurance.Services;

/// <summary>Settings under <c>Assurance</c>.</summary>
public sealed class AssuranceOptions
{
    public const string Section = "Assurance";

    /// <summary>
    /// How long sealed days and the facts behind them are kept: the audit period plus a year. Older ones are
    /// deleted, so the oldest kept day's link to the one before it points at a day that's gone, by design.
    /// </summary>
    public int RetentionDays { get; set; } = 730;

    /// <summary>A name for this flock in the evidence, such as <c>acme-prod</c>, when one GRC platform reads several.</summary>
    public string Instance { get; set; } = "flock";

    /// <summary>How often the sealer looks for days to seal and notes the review policy in force.</summary>
    public TimeSpan SealerInterval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>The review waits the risk profile accepts. Part of the risk profile, so changing them needs a cyber lead's approval.</summary>
    public ReviewSlaOptions ReviewSla { get; } = new();

    /// <summary>The longest risk acceptance the risk profile allows, in days.</summary>
    public int MaxAcceptanceDays { get; set; } = 180;

    /// <summary>
    /// How long the review policy may differ from the approved risk profile before it counts as drift: the time
    /// a cyber lead has to approve a change an admin made. Part of the risk profile.
    /// </summary>
    public int DriftGraceHours { get; set; } = 24;

    /// <summary>The key days are signed with.</summary>
    public SigningOptions Signing { get; } = new();

    /// <summary>How long a fix may wait before it's overdue. Part of the risk profile.</summary>
    public PatchWindowOptions Patching { get; } = new();

    /// <summary>Release SBOMs and application exposure.</summary>
    public ProductOptions Products { get; } = new();
}

/// <summary>
/// Patch windows: how long after a fix is available a release may still ship the vulnerable version. The defaults
/// follow the Australian ISM (ISM-1876, ISM-1690, ISM-1693): 48 hours for critical or exploited vulnerabilities,
/// two weeks for internet-facing applications, a month for the rest.
/// </summary>
public sealed class PatchWindowOptions
{
    /// <summary>For a critical, known exploited (CISA KEV) or malicious advisory, whatever the application.</summary>
    public int CriticalHours { get; set; } = 48;

    /// <summary>For an internet-facing application.</summary>
    public int InternetFacingDays { get; set; } = 14;

    /// <summary>For every other application.</summary>
    public int OtherDays { get; set; } = 30;
}

/// <summary>Settings under <c>Assurance:Products</c>.</summary>
public sealed class ProductOptions
{
    /// <summary>How often each application's exposure is worked out again, and changes announced.</summary>
    public TimeSpan EvaluateInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The largest SBOM flock accepts, in bytes.</summary>
    public int MaxSbomBytes { get; set; } = 20 * 1024 * 1024;

    /// <summary>The most components an SBOM may list.</summary>
    public int MaxComponents { get; set; } = 20_000;

    /// <summary>
    /// Package URL prefixes of your own packages, such as <c>pkg:npm/%40acme/</c>: they're built in house, so they
    /// aren't expected in the flock and aren't checked against public advisories.
    /// </summary>
    public List<string> FirstParty { get; } = [];
}

/// <summary>Review waits, in hours from a request to its decision, that the risk profile accepts.</summary>
public sealed class ReviewSlaOptions
{
    public int MedianHours { get; set; } = 24;

    public int P95Hours { get; set; } = 72;
}

/// <summary>
/// The evidence signing key: an ECDSA P-256 private key in PEM (PKCS#8 or SEC1), given inline or as a file
/// (a Kubernetes secret, or a Key Vault secret mounted by the CSI driver). The super admin owns it.
/// </summary>
public sealed class SigningOptions
{
    /// <summary>The key itself, in PEM.</summary>
    public string? Key { get; set; }

    /// <summary>A file holding the key, in PEM.</summary>
    public string? KeyFile { get; set; }

    /// <summary>
    /// Make a throwaway key at start-up, for development and the journey tests only: days it signs can't be
    /// verified after a restart. Ignored when a key is given.
    /// </summary>
    public bool Ephemeral { get; set; }
}
