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
