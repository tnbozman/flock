namespace Flock.Modules.Identity.Contracts;

/// <summary>
/// The roles flock understands. Identity providers grant them directly (an app role or
/// realm role with the same value) or through <c>RoleMap</c> in a provider's settings.
/// </summary>
public static class FlockRoles
{
    /// <summary>Can see the flock: which versions are approved, penned or lost.</summary>
    public const string Reader = "flock.reader";

    /// <summary>Can ask for new packages to join the flock.</summary>
    public const string Requester = "flock.requester";

    /// <summary>Can approve or reject requested versions.</summary>
    public const string Reviewer = "flock.reviewer";

    /// <summary>Can record a risk assessment (the vet check) on a penned version.</summary>
    public const string Assessor = "flock.assessor";

    /// <summary>Can manage flock's own settings.</summary>
    public const string Admin = "flock.admin";

    public static readonly IReadOnlyList<string> All = [Reader, Requester, Reviewer, Assessor, Admin];
}

/// <summary>Authorization policies other modules put on their endpoints.</summary>
public static class FlockPolicies
{
    /// <summary>Any flock role. Signed in without one, a person sees only their own profile.</summary>
    public const string ReadFlock = "flock.read";

    public const string Request = "flock.request";

    public const string Review = "flock.review";

    public const string Assess = "flock.assess";

    public const string Administer = "flock.administer";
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
}
