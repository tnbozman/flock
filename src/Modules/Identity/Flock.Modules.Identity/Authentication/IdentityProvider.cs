using Flock.Modules.Identity.Contracts;
using Microsoft.Extensions.Configuration;

namespace Flock.Modules.Identity.Authentication;

/// <summary>Which claim shapes a provider issues.</summary>
public enum IdentityProviderKind
{
    /// <summary>Any standards-based OpenID Connect provider. Roles come from <c>RoleClaim</c>.</summary>
    Oidc,

    /// <summary>Keycloak: roles in <c>realm_access</c> and <c>resource_access</c>.</summary>
    Keycloak,

    /// <summary>Microsoft Entra ID: app roles in <c>roles</c>, group object ids in <c>groups</c>.</summary>
    Entra,

    /// <summary>
    /// A CI system's workload identity, such as GitHub Actions or GitLab CI: its tokens name the repository a job
    /// runs in, never a person. It grants no role; it may only record release SBOMs for applications that list
    /// that repository. Nobody signs in to the web app with it.
    /// </summary>
    Workload,
}

/// <summary>One identity provider as written in configuration under <c>Identity:Providers:&lt;name&gt;</c>.</summary>
public sealed class IdentityProviderOptions
{
    public IdentityProviderKind Kind { get; set; } = IdentityProviderKind.Oidc;

    /// <summary>Shown on the sign-in button.</summary>
    public string? DisplayName { get; set; }

    /// <summary>The issuer, as it appears in tokens. Derived from <see cref="TenantId"/> for Entra ID.</summary>
    public string? Authority { get; set; }

    /// <summary>Where flock itself fetches metadata and keys, when that differs from the public authority.</summary>
    public string? MetadataAddress { get; set; }

    /// <summary>Entra ID only: the directory (tenant) id.</summary>
    public string? TenantId { get; set; }

    /// <summary>Entra ID only: the cloud's sign-in host, for sovereign clouds.</summary>
    public string Instance { get; set; } = "https://login.microsoftonline.com/";

    /// <summary>The web app's (public) client id at the provider.</summary>
    public string? ClientId { get; set; }

    /// <summary>Accepted <c>aud</c> values. Entra ID defaults to the client id and <c>api://&lt;client id&gt;</c>.</summary>
    public List<string> Audiences { get; set; } = [];

    /// <summary>Scopes the web app asks for.</summary>
    public List<string> Scopes { get; set; } = [];

    /// <summary>Generic OIDC only: the claim that carries role or group values.</summary>
    public string RoleClaim { get; set; } = "roles";

    /// <summary>Maps a provider's role or group value to a flock role.</summary>
    public Dictionary<string, string> RoleMap { get; set; } = [];

    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Workload only: the claim naming the repository a job runs in (GitHub: <c>repository</c>; GitLab: <c>project_path</c>).</summary>
    public string RepositoryClaim { get; set; } = "repository";

    /// <summary>Workload only: put before the claim's value to name the repository as applications list it, such as <c>github.com/</c>.</summary>
    public string RepositoryPrefix { get; set; } = "github.com/";
}

/// <summary>A provider after validation, with every derived value filled in.</summary>
public sealed record IdentityProvider(
    string Name,
    IdentityProviderKind Kind,
    string DisplayName,
    string Issuer,
    IReadOnlyList<string> ValidIssuers,
    string MetadataAddress,
    string ClientId,
    IReadOnlyList<string> Audiences,
    IReadOnlyList<string> Scopes,
    string RoleClaim,
    IReadOnlyDictionary<string, string> RoleMap,
    bool RequireHttpsMetadata,
    string RepositoryClaim = "repository",
    string RepositoryPrefix = "github.com/")
{
    /// <summary>The authentication scheme that validates this provider's tokens.</summary>
    public string Scheme => "flock-" + Name;

    /// <summary>Validates <paramref name="options"/> and fills in defaults. Misconfiguration stops startup.</summary>
    public static IdentityProvider From(string name, IdentityProviderOptions options)
    {
        string Require(string? value, string setting) =>
            string.IsNullOrWhiteSpace(value)
                ? throw new InvalidOperationException($"Identity provider '{name}' needs {setting}.")
                : value.Trim();

        var workload = options.Kind == IdentityProviderKind.Workload;
        var clientId = workload ? options.ClientId?.Trim() ?? string.Empty : Require(options.ClientId, "ClientId");
        if (workload && options.RoleMap.Count > 0)
        {
            throw new InvalidOperationException(
                $"Identity provider '{name}' is a CI workload identity, which can't be given flock roles: remove its RoleMap.");
        }

        string issuer;
        List<string> validIssuers;
        var audiences = options.Audiences.Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
        var scopes = options.Scopes.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();

        if (options.Kind == IdentityProviderKind.Entra)
        {
            var tenant = Require(options.TenantId, "TenantId");
            if (!Guid.TryParse(tenant, out _))
            {
                throw new InvalidOperationException(
                    $"Identity provider '{name}': TenantId must be the directory (tenant) id, a GUID. Multi-tenant sign-in isn't supported.");
            }

            issuer = $"{options.Instance.TrimEnd('/')}/{tenant}/v2.0";

            // Entra ID issues v1 tokens unless the app registration sets accessTokenAcceptedVersion to 2.
            validIssuers = [issuer, $"https://sts.windows.net/{tenant}/"];
            if (audiences.Count == 0)
            {
                audiences = [clientId, $"api://{clientId}"];
            }

            if (scopes.Count == 0)
            {
                scopes = ["openid", "profile", "email", $"api://{clientId}/access_as_user"];
            }
        }
        else
        {
            issuer = Require(options.Authority, "Authority").TrimEnd('/');
            validIssuers = [issuer];
            if (scopes.Count == 0)
            {
                scopes = ["openid", "profile", "email"];
            }
        }

        if (audiences.Count == 0)
        {
            throw new InvalidOperationException($"Identity provider '{name}' needs Audiences: the aud value(s) its access tokens carry for flock.");
        }

        var roleMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in options.RoleMap)
        {
            if (!FlockRoles.All.Contains(to))
            {
                throw new InvalidOperationException(
                    $"Identity provider '{name}' maps '{from}' to '{to}', which isn't a flock role ({string.Join(", ", FlockRoles.All)}).");
            }

            roleMap[from] = to;
        }

        var metadata = string.IsNullOrWhiteSpace(options.MetadataAddress) ? issuer : options.MetadataAddress.TrimEnd('/');
        if (!metadata.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
        {
            metadata += "/.well-known/openid-configuration";
        }

        return new IdentityProvider(
            Name: name.ToLowerInvariant(),
            Kind: options.Kind,
            DisplayName: string.IsNullOrWhiteSpace(options.DisplayName) ? DefaultDisplayName(options.Kind, name) : options.DisplayName,
            Issuer: issuer,
            ValidIssuers: validIssuers,
            MetadataAddress: metadata,
            ClientId: clientId,
            Audiences: audiences,
            Scopes: scopes,
            RoleClaim: options.RoleClaim,
            RoleMap: roleMap,
            RequireHttpsMetadata: options.RequireHttpsMetadata,
            RepositoryClaim: options.RepositoryClaim,
            RepositoryPrefix: options.RepositoryPrefix ?? string.Empty);
    }

    private static string DefaultDisplayName(IdentityProviderKind kind, string name) => kind switch
    {
        IdentityProviderKind.Entra => "Microsoft Entra ID",
        IdentityProviderKind.Keycloak => "Keycloak",
        IdentityProviderKind.Workload => $"CI ({name})",
        _ => name,
    };
}

/// <summary>The providers flock trusts, read once from configuration.</summary>
public sealed class IdentityProviderRegistry(IReadOnlyList<IdentityProvider> providers)
{
    public const string Section = "Identity:Providers";

    public IReadOnlyList<IdentityProvider> All { get; } = providers;

    /// <summary>The providers people sign in with: every one but CI workload identities.</summary>
    public IReadOnlyList<IdentityProvider> People { get; } = [.. providers.Where(p => p.Kind != IdentityProviderKind.Workload)];

    public static IdentityProviderRegistry FromConfiguration(IConfiguration configuration)
    {
        var providers = configuration.GetSection(Section).GetChildren()
            .Select(section => IdentityProvider.From(section.Key, section.Get<IdentityProviderOptions>() ?? new IdentityProviderOptions()))
            .ToList();
        return new IdentityProviderRegistry(providers);
    }

    /// <summary>The provider that issued a token, matched on its <c>iss</c> claim; null when no provider did.</summary>
    public IdentityProvider? FindByIssuer(string? issuer)
    {
        if (string.IsNullOrEmpty(issuer))
        {
            return null;
        }

        var normalised = issuer.TrimEnd('/');
        return All.FirstOrDefault(p => p.ValidIssuers.Any(i => string.Equals(i.TrimEnd('/'), normalised, StringComparison.Ordinal)));
    }
}
