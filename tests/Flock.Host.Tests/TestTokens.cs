using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Flock.Host.Tests;

/// <summary>
/// Signs tokens shaped like the ones Keycloak and Microsoft Entra ID issue, so sign-in can be
/// tested without either. The host trusts <see cref="Key"/> in place of the providers' keys.
/// </summary>
public static class TestTokens
{
    public const string KeycloakIssuer = "https://keycloak.test/realms/flock";
    public const string EntraTenant = "11111111-1111-1111-1111-111111111111";
    public const string EntraClient = "22222222-2222-2222-2222-222222222222";
    public const string EntraIssuerV2 = $"https://login.microsoftonline.com/{EntraTenant}/v2.0";
    public const string EntraIssuerV1 = $"https://sts.windows.net/{EntraTenant}/";
    public const string EntraReviewersGroup = "9f0b2c1e-0000-4000-8000-000000000001";

    public static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "test-key" };

    /// <summary>A key nobody trusts, for forged tokens.</summary>
    public static readonly RsaSecurityKey ForgedKey = new(RSA.Create(2048)) { KeyId = "test-key" };

    public static string Create(string issuer, string audience, Dictionary<string, object> claims, SecurityKey? key = null, DateTime? expires = null)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = now.AddMinutes(-10),
            NotBefore = now.AddMinutes(-10),
            Expires = expires ?? now.AddMinutes(10),
            SigningCredentials = new SigningCredentials(key ?? Key, SecurityAlgorithms.RsaSha256),
        });
    }

    /// <summary>A Keycloak access token for the dev realm's flock-web client.</summary>
    public static string Keycloak(string subject, params string[] realmRoles) =>
        Create(KeycloakIssuer, "flock-api", new()
        {
            ["sub"] = subject,
            ["name"] = $"Keycloak {subject}",
            ["email"] = $"{subject}@example.com",
            ["azp"] = "flock-web",
            ["realm_access"] = new Dictionary<string, object> { ["roles"] = realmRoles },
        });

    public const string GitHubActionsIssuer = "https://token.actions.githubusercontent.com";
    public const string GitHubActionsAudience = "https://flock.test";

    /// <summary>
    /// A GitHub Actions OIDC token, as a workflow with <c>permissions: id-token: write</c> asks for one: it names the
    /// repository and the job's ref, never a person. flock ignores any roles it carries.
    /// </summary>
    public static string GitHubActions(string repository, string environment = "production") =>
        Create(GitHubActionsIssuer, GitHubActionsAudience, new()
        {
            ["sub"] = $"repo:{repository}:environment:{environment}",
            ["repository"] = repository,
            ["repository_owner"] = repository.Split('/')[0],
            ["ref"] = "refs/heads/main",
            ["environment"] = environment,
            ["workflow"] = "release",
            ["roles"] = new[] { "flock.admin" }, // ignored: a workload identity is never given a role
        });

    /// <summary>An Entra ID access token, v2 by default, with app roles and optional groups.</summary>
    public static string Entra(
        string objectId,
        string[] appRoles,
        string[]? groups = null,
        bool groupsOverage = false,
        string issuer = EntraIssuerV2,
        string audience = EntraClient)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = "pairwise-" + objectId,
            ["oid"] = objectId,
            ["tid"] = EntraTenant,
            ["name"] = $"Entra {objectId[..8]}",
            ["preferred_username"] = $"{objectId[..8]}@contoso.example",
            ["ver"] = issuer == EntraIssuerV1 ? "1.0" : "2.0",
            ["scp"] = "access_as_user",
            ["roles"] = appRoles,
        };
        if (groups is not null)
        {
            claims["groups"] = groups;
        }

        if (groupsOverage)
        {
            claims["_claim_names"] = new Dictionary<string, object> { ["groups"] = "src1" };
            claims["_claim_sources"] = new Dictionary<string, object>
            {
                ["src1"] = new Dictionary<string, object> { ["endpoint"] = "https://graph.microsoft.com/v1.0/users/x/getMemberObjects" },
            };
        }

        return Create(issuer, audience, claims);
    }
}
