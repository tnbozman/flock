using System.Security.Claims;
using Flock.Modules.Identity.Authentication;
using Flock.Modules.Identity.Contracts;

namespace Flock.Modules.Identity.Tests;

/// <summary>
/// Contract tests for each provider's claim shapes, written from the providers' documented
/// token formats. Entra ID can't be signed into in CI, so these pin down what flock expects.
/// </summary>
public sealed class ClaimsReaderTests
{
    private static readonly IdentityProvider Keycloak = IdentityProvider.From("keycloak", new IdentityProviderOptions
    {
        Kind = IdentityProviderKind.Keycloak,
        Authority = "https://id.example.com/realms/flock",
        ClientId = "flock-web",
        Audiences = ["flock-api"],
        RoleMap = { ["/platform-team"] = FlockRoles.Developer },
    });

    private static readonly IdentityProvider Entra = IdentityProvider.From("entra", new IdentityProviderOptions
    {
        Kind = IdentityProviderKind.Entra,
        TenantId = "11111111-1111-1111-1111-111111111111",
        ClientId = "22222222-2222-2222-2222-222222222222",
        RoleMap =
        {
            ["Flock.Reviewer"] = FlockRoles.TeamLead,
            ["9f0b2c1e-0000-4000-8000-000000000001"] = FlockRoles.Reader,
        },
    });

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    private static ClaimsPrincipal Json(ClaimsPrincipal principal, string type, string json)
    {
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(type, json, "JSON"));
        return principal;
    }

    [Fact]
    public void Keycloak_realm_client_and_group_roles_are_read()
    {
        var principal = Principal(("sub", "kc-123"), ("name", "Alice Shepherd"), ("email", "alice@example.com"), ("groups", "/platform-team"));
        Json(principal, "realm_access", """{"roles":["flock.reader","offline_access"]}""");
        Json(principal, "resource_access", """{"flock-api":{"roles":["flock.team-lead"]},"account":{"roles":["manage-account"]}}""");

        var identity = new KeycloakClaimsReader().Read(principal, Keycloak);

        Assert.Equal("kc-123", identity.Subject);
        Assert.Equal("Alice Shepherd", identity.DisplayName);
        Assert.Equal("alice@example.com", identity.Email);
        Assert.Equal([FlockRoles.Developer, FlockRoles.Reader, FlockRoles.TeamLead], RoleMapper.Map(Keycloak, identity.RoleValues));
    }

    [Fact]
    public void Entra_ID_uses_the_object_id_and_maps_app_roles_and_groups()
    {
        var principal = Principal(
            ("sub", "pairwise-subject"),
            ("oid", "aaaaaaaa-0000-4000-8000-000000000001"),
            ("tid", "11111111-1111-1111-1111-111111111111"),
            ("name", "Bo Peep"),
            ("preferred_username", "bo@contoso.example"),
            ("roles", "Flock.Reviewer"),
            ("roles", "flock.cyber-lead"),
            ("groups", "9f0b2c1e-0000-4000-8000-000000000001"),
            ("groups", "an-unmapped-group"));

        var identity = new EntraClaimsReader().Read(principal, Entra);

        Assert.Equal("aaaaaaaa-0000-4000-8000-000000000001", identity.Subject);
        Assert.Equal("bo@contoso.example", identity.Email);
        Assert.Empty(identity.Warnings);
        Assert.Equal([FlockRoles.CyberLead, FlockRoles.Reader, FlockRoles.TeamLead], RoleMapper.Map(Entra, identity.RoleValues));
    }

    [Fact]
    public void Entra_ID_groups_overage_is_flagged_not_guessed()
    {
        var principal = Principal(("oid", "aaaaaaaa-0000-4000-8000-000000000002"), ("roles", "Flock.Reviewer"));
        Json(principal, "_claim_names", """{"groups":"src1"}""");
        Json(principal, "_claim_sources", """{"src1":{"endpoint":"https://graph.microsoft.com/v1.0/users/x/getMemberObjects"}}""");

        var identity = new EntraClaimsReader().Read(principal, Entra);

        Assert.Equal([IdentityWarnings.GroupsOverage], identity.Warnings);
        Assert.Equal([FlockRoles.TeamLead], RoleMapper.Map(Entra, identity.RoleValues));
    }

    [Fact]
    public void Entra_ID_implicit_flow_overage_marker_is_flagged()
    {
        var principal = Principal(("oid", "aaaaaaaa-0000-4000-8000-000000000003"), ("hasgroups", "true"));

        Assert.Equal([IdentityWarnings.GroupsOverage], new EntraClaimsReader().Read(principal, Entra).Warnings);
    }

    [Fact]
    public void Generic_OIDC_reads_the_configured_role_claim()
    {
        var provider = IdentityProvider.From("okta", new IdentityProviderOptions
        {
            Authority = "https://example.okta.com",
            ClientId = "flock-web",
            Audiences = ["api://flock"],
            RoleClaim = "groups",
            RoleMap = { ["flock-reviewers"] = FlockRoles.TeamLead },
        });
        var principal = Principal(("sub", "00u1"), ("groups", "flock-reviewers"), ("roles", "flock.admin"));

        var identity = new OidcClaimsReader().Read(principal, provider);

        Assert.Equal([FlockRoles.TeamLead], RoleMapper.Map(provider, identity.RoleValues));
    }

    [Fact]
    public void Unrecognised_values_grant_nothing()
    {
        Assert.Empty(RoleMapper.Map(Entra, ["Global Administrator", "flock.superuser", ""]));
    }

    [Fact]
    public void A_token_without_a_subject_is_unexpected()
    {
        Assert.Throws<InvalidOperationException>(() => new KeycloakClaimsReader().Read(Principal(("name", "nobody")), Keycloak));
    }

    [Fact]
    public void A_CI_workload_identity_reads_the_repository_and_no_roles()
    {
        var github = IdentityProvider.From("github", new IdentityProviderOptions
        {
            Kind = IdentityProviderKind.Workload,
            Authority = "https://token.actions.githubusercontent.com",
            Audiences = ["https://flock.example.com"],
        });
        var principal = Principal(("sub", "repo:acme/payments-api:environment:production"), ("repository", "acme/payments-api"), ("roles", FlockRoles.Admin));

        var identity = new WorkloadClaimsReader().Read(principal, github);

        Assert.Equal("repo:acme/payments-api:environment:production", identity.Subject);
        Assert.Equal("github.com/acme/payments-api", identity.Repository);
        Assert.Empty(identity.RoleValues);
        Assert.Equal("CI github.com/acme/payments-api", identity.DisplayName);
    }
}
