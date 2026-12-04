using System.Security.Claims;
using System.Text.Json;
using Flock.Modules.Identity.Contracts;

namespace Flock.Modules.Identity.Authentication;

/// <summary>Who signed in, read from a validated token in the provider's own claim shapes.</summary>
public sealed record ExternalIdentity(
    string Subject,
    string? Email,
    string DisplayName,
    IReadOnlyList<string> RoleValues,
    IReadOnlyList<string> Warnings)
{
    /// <summary>For a CI workload identity, the repository its job runs in, as applications list it.</summary>
    public string? Repository { get; init; }
}

/// <summary>Stable warning codes, shown to the person and documented in <c>docs/errors.md</c>.</summary>
public static class IdentityWarnings
{
    /// <summary>Entra ID left the groups out of the token because the person is in too many.</summary>
    public const string GroupsOverage = "identity.groups-overage";

    /// <summary>Provisioning deactivated the person, so flock grants them no role until they're active again.</summary>
    public const string Deprovisioned = "identity.deprovisioned";
}

/// <summary>Reads one kind of provider's claims. One implementation per <see cref="IdentityProviderKind"/>.</summary>
public interface IProviderClaimsReader
{
    IdentityProviderKind Kind { get; }

    ExternalIdentity Read(ClaimsPrincipal principal, IdentityProvider provider);
}

internal static class ClaimsExtensions
{
    public static string? First(this ClaimsPrincipal principal, params string[] types) =>
        types.Select(t => principal.FindFirst(t)?.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    public static IEnumerable<string> All(this ClaimsPrincipal principal, string type) =>
        principal.FindAll(type).Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v));

    public static string DisplayNameOr(this ClaimsPrincipal principal, string fallback) =>
        principal.First("name", "preferred_username", "email") ?? fallback;

    public static string RequireSubject(this ClaimsPrincipal principal, params string[] types) =>
        principal.First(types) ?? throw new InvalidOperationException($"The token has none of the subject claims {string.Join(", ", types)}.");
}

/// <summary>Standards-based OIDC: roles come from the configured <c>RoleClaim</c>.</summary>
internal sealed class OidcClaimsReader : IProviderClaimsReader
{
    public IdentityProviderKind Kind => IdentityProviderKind.Oidc;

    public ExternalIdentity Read(ClaimsPrincipal principal, IdentityProvider provider)
    {
        var subject = principal.RequireSubject("sub");
        return new ExternalIdentity(
            subject,
            principal.First("email"),
            principal.DisplayNameOr(subject),
            principal.All(provider.RoleClaim).ToList(),
            []);
    }
}

/// <summary>Keycloak: realm roles, client roles for flock's clients, and groups when a group mapper adds them.</summary>
internal sealed class KeycloakClaimsReader : IProviderClaimsReader
{
    public IdentityProviderKind Kind => IdentityProviderKind.Keycloak;

    public ExternalIdentity Read(ClaimsPrincipal principal, IdentityProvider provider)
    {
        var subject = principal.RequireSubject("sub");
        var roles = new List<string>();
        roles.AddRange(RolesIn(principal.FindFirst("realm_access")?.Value));

        if (principal.FindFirst("resource_access")?.Value is { } resourceAccess)
        {
            using var json = JsonDocument.Parse(resourceAccess);
            foreach (var client in provider.Audiences.Append(provider.ClientId))
            {
                if (json.RootElement.TryGetProperty(client, out var access))
                {
                    roles.AddRange(RolesIn(access.GetRawText()));
                }
            }
        }

        roles.AddRange(principal.All("groups"));
        roles.AddRange(principal.All("roles"));

        return new ExternalIdentity(subject, principal.First("email"), principal.DisplayNameOr(subject), roles, []);
    }

    private static List<string> RolesIn(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array
            ? roles.EnumerateArray().Select(r => r.GetString()).OfType<string>().ToList()
            : [];
    }
}

/// <summary>
/// Microsoft Entra ID. The person is identified by their object id (<c>oid</c>), which is the
/// same in every app in the tenant, unlike <c>sub</c>. Roles are app roles (<c>roles</c>) and,
/// when the app registration emits them, group object ids (<c>groups</c>).
/// </summary>
internal sealed class EntraClaimsReader : IProviderClaimsReader
{
    public IdentityProviderKind Kind => IdentityProviderKind.Entra;

    public ExternalIdentity Read(ClaimsPrincipal principal, IdentityProvider provider)
    {
        var subject = principal.RequireSubject("oid", "sub");
        var roles = principal.All("roles").Concat(principal.All("groups")).ToList();

        var warnings = new List<string>();
        if (HasGroupsOverage(principal))
        {
            warnings.Add(IdentityWarnings.GroupsOverage);
        }

        return new ExternalIdentity(
            subject,
            principal.First("email", "preferred_username", "upn"),
            principal.DisplayNameOr(subject),
            roles,
            warnings);
    }

    // Past 200 groups (6 in implicit flows) Entra ID drops the groups claim and points to
    // Microsoft Graph instead. flock doesn't call Graph: assign app roles to avoid this.
    private static bool HasGroupsOverage(ClaimsPrincipal principal)
    {
        if (principal.HasClaim(c => c.Type == "hasgroups"))
        {
            return true;
        }

        if (principal.FindFirst("_claim_names")?.Value is not { } names)
        {
            return false;
        }

        using var doc = JsonDocument.Parse(names);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("groups", out _);
    }
}

/// <summary>
/// A CI workload identity: the job's repository, and no roles whatever the token carries. The subject is the
/// token's <c>sub</c>, such as <c>repo:acme/payments-api:environment:production</c>.
/// </summary>
internal sealed class WorkloadClaimsReader : IProviderClaimsReader
{
    public IdentityProviderKind Kind => IdentityProviderKind.Workload;

    public ExternalIdentity Read(ClaimsPrincipal principal, IdentityProvider provider)
    {
        var subject = principal.RequireSubject("sub");
        var repository = principal.First(provider.RepositoryClaim) is { } value ? provider.RepositoryPrefix + value.Trim('/') : null;
        return new ExternalIdentity(subject, null, repository is null ? subject : $"CI {repository}", [], []) { Repository = repository };
    }
}

/// <summary>Turns provider role and group values into flock roles. Anything unrecognised grants nothing.</summary>
public static class RoleMapper
{
    public static IReadOnlyList<string> Map(IdentityProvider provider, IEnumerable<string> values)
    {
        var roles = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (provider.RoleMap.TryGetValue(value, out var mapped))
            {
                roles.Add(mapped);
            }
            else if (FlockRoles.All.FirstOrDefault(r => string.Equals(r, value, StringComparison.OrdinalIgnoreCase)) is { } direct)
            {
                roles.Add(direct);
            }
        }

        return [.. roles];
    }
}
