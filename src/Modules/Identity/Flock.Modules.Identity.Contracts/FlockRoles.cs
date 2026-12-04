namespace Flock.Modules.Identity.Contracts;

/// <summary>
/// The roles flock understands: the jobs people do. Identity providers grant them directly (an
/// app role or realm role with the same value) or through <c>RoleMap</c> in a provider's settings.
/// What each role may do is decided once, in <see cref="FlockPolicies.Grants"/>.
/// </summary>
public static class FlockRoles
{
    /// <summary>
    /// Owns flock's keys and vaults: signing keys, upstream registry credentials and the secrets
    /// flock holds for its integrations. Also runs flock's settings, like an admin. Approving and
    /// assessing stay separate duties: a super admin needs the team lead or cyber lead role for those.
    /// </summary>
    public const string SuperAdmin = "flock.super-admin";

    /// <summary>Runs flock's settings: policy, providers, integrations. Holds no keys and decides no packages.</summary>
    public const string Admin = "flock.admin";

    /// <summary>Decides which packages join the flock: approves or rejects requests, and can request too.</summary>
    public const string TeamLead = "flock.team-lead";

    /// <summary>
    /// Security: records risk assessments (the vet check), decides on CVEs, releases or keeps
    /// versions in quarantine, and scans the flock for new advisories.
    /// </summary>
    public const string CyberLead = "flock.cyber-lead";

    /// <summary>Installs from the flock and asks for new packages.</summary>
    public const string Developer = "flock.developer";

    /// <summary>
    /// Sees the flock and installs from it, nothing more. For CI and service accounts; personal
    /// access tokens act with this role whatever their owner holds.
    /// </summary>
    public const string Reader = "flock.reader";

    /// <summary>
    /// A machine, not a person: the GRC collector (such as Evidence Hound) that reads flock's governance
    /// evidence. Grants <see cref="FlockPolicies.Evidence"/> and nothing else, not even a look at the flock,
    /// so a collector's credentials can't read the audit trail or change anything. Give it to a service
    /// principal (client credentials), never to a person.
    /// </summary>
    public const string EvidenceCollector = "flock.evidence-collector";

    /// <summary>The roles people hold.</summary>
    public static readonly IReadOnlyList<string> People = [SuperAdmin, Admin, TeamLead, CyberLead, Developer, Reader];

    public static readonly IReadOnlyList<string> All = [.. People, EvidenceCollector];
}

/// <summary>
/// Authorization policies other modules put on their endpoints, and the roles that satisfy each.
/// A role grants nothing that isn't listed here.
/// </summary>
public static class FlockPolicies
{
    /// <summary>Any flock role. Signed in without one, a person sees only their own profile.</summary>
    public const string ReadFlock = "flock.read";

    /// <summary>Ask for packages to join the flock.</summary>
    public const string Request = "flock.request";

    /// <summary>Approve or reject requests.</summary>
    public const string Review = "flock.review";

    /// <summary>Record risk assessments, decide on CVEs and quarantine, scan for advisories.</summary>
    public const string Assess = "flock.assess";

    /// <summary>Run flock's settings.</summary>
    public const string Administer = "flock.administer";

    /// <summary>
    /// Count the flock now: look for every approved version upstream, so lost sheep leave. It only
    /// ever takes versions out, so it isn't a package decision.
    /// </summary>
    public const string CountFlock = "flock.count";

    /// <summary>Read the audit trail: who did what in flock, and when.</summary>
    public const string Audit = "flock.audit";

    /// <summary>
    /// Read flock's governance evidence: the signed day files, the checks behind them and the risk profile.
    /// Read-only; the collector role holds it alone, and the people who already read the audit trail.
    /// </summary>
    public const string Evidence = "flock.evidence";

    /// <summary>
    /// Record a release's SBOM for an application (<c>POST /api/v1/applications/{key}/sboms</c>). A CI workload
    /// identity holds it for the applications that list its repository; people hold it through these roles, and
    /// Assurance lets a team lead record only for their own team's applications.
    /// </summary>
    public const string SbomWrite = "flock.sbom.write";

    /// <summary>Manage keys and vaults: signing keys, upstream credentials, integration secrets.</summary>
    public const string ManageSecrets = "flock.manage-secrets";

    /// <summary>
    /// Add a note to a request or a package version: plain text that advises the people who decide, and decides
    /// nothing. Agent tokens with the <see cref="AgentScopes.Note"/> scope hold it too.
    /// </summary>
    public const string Note = "flock.note";

    /// <summary>
    /// Provision people and teams over SCIM 2.0 (<c>/scim/v2</c>). No role grants it: only a provisioning
    /// token a super admin created (Keys and vaults) satisfies it, and such a token can do nothing else.
    /// </summary>
    public const string Provision = "flock.provision";

    /// <summary>Which roles satisfy each policy. The single source of truth for the API and the web app.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Grants = new Dictionary<string, IReadOnlyList<string>>
    {
        [ReadFlock] = FlockRoles.People,
        [Request] = [FlockRoles.Developer, FlockRoles.TeamLead],
        [Review] = [FlockRoles.TeamLead],
        [Assess] = [FlockRoles.CyberLead],
        [CountFlock] = [FlockRoles.CyberLead, FlockRoles.Admin, FlockRoles.SuperAdmin],
        [Administer] = [FlockRoles.Admin, FlockRoles.SuperAdmin],
        [Audit] = [FlockRoles.CyberLead, FlockRoles.Admin, FlockRoles.SuperAdmin],
        [ManageSecrets] = [FlockRoles.SuperAdmin],
        [Evidence] = [FlockRoles.EvidenceCollector, FlockRoles.CyberLead, FlockRoles.Admin, FlockRoles.SuperAdmin],
        [SbomWrite] = [FlockRoles.TeamLead, FlockRoles.Admin, FlockRoles.SuperAdmin],
        [Note] = [FlockRoles.Developer, FlockRoles.TeamLead, FlockRoles.CyberLead],
    };

    /// <summary>
    /// The only policies an agent token can ever satisfy, and the scope it needs for each. Agents advise; a person
    /// decides. No decision policy (review, assess, administer, audit, count, secrets, evidence, SBOMs, provisioning)
    /// is listed, and the architecture tests fail if one is: those refuse any principal carrying
    /// <see cref="FlockClaimTypes.Agent"/>, whatever else it holds.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> AgentScopesFor = new Dictionary<string, string>
    {
        [ReadFlock] = AgentScopes.Read,
        [Request] = AgentScopes.Request,
        [Note] = AgentScopes.Note,
    };

    /// <summary>The policies a person holding <paramref name="roles"/> satisfies, in a stable order.</summary>
    public static IReadOnlyList<string> For(IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var held = roles.ToHashSet(StringComparer.Ordinal);
        return [.. Grants.Where(g => g.Value.Any(held.Contains)).Select(g => g.Key).Order(StringComparer.Ordinal)];
    }
}

/// <summary>
/// What an agent token may do. Every agent token can read; request and note are ticked when the token is made, and
/// only by someone who may do them. There is no scope for approving, rejecting or assessing: a person always decides.
/// </summary>
public static class AgentScopes
{
    /// <summary>Read the flock: package status, advisories, fix paths, requests and notes. Always granted.</summary>
    public const string Read = "read";

    /// <summary>Ask for packages, as the token's person or team would.</summary>
    public const string Request = "request";

    /// <summary>Add notes to requests and package versions.</summary>
    public const string Note = "note";

    public static readonly IReadOnlyList<string> All = [Read, Request, Note];
}

/// <summary>Claims flock adds to a signed-in principal after mapping the provider's claims.</summary>
public static class FlockClaimTypes
{
    public const string Role = "flock_role";

    public const string Provider = "flock_provider";

    public const string Subject = "flock_subject";

    public const string Warning = "flock_warning";

    /// <summary>Present when the person signed in with a personal access token; its value is the token's id.</summary>
    public const string AccessToken = "flock_token";

    /// <summary>
    /// Present only on a CI workload identity (a GitHub Actions job, say); its value is the repository the job runs
    /// in, such as <c>github.com/acme/payments-api</c>. Such a principal holds no role.
    /// </summary>
    public const string Repository = "flock_repository";

    /// <summary>Present only on a SCIM client signed in with a provisioning token; its value is the token's id.</summary>
    public const string ProvisioningToken = "flock_provisioning";

    /// <summary>
    /// Present only on an agent signed in with an agent token; its value is the token's id. Such a principal holds no
    /// role, only <see cref="Scope"/> claims, and no decision policy accepts it.
    /// </summary>
    public const string Agent = "flock_agent";

    /// <summary>The agent token's name, as its maker called it, such as <c>flock agent</c>.</summary>
    public const string AgentName = "flock_agent_name";

    /// <summary>One of an agent token's <see cref="AgentScopes"/>; one claim per scope.</summary>
    public const string Scope = "flock_scope";
}
