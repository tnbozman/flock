using Flock.Modules.Identity.Authentication;
using Flock.Modules.Identity.Contracts;
using Microsoft.Extensions.Configuration;

namespace Flock.Modules.Identity.Tests;

public sealed class IdentityProviderTests
{
    private const string Tenant = "11111111-1111-1111-1111-111111111111";
    private const string Client = "22222222-2222-2222-2222-222222222222";

    private static IdentityProviderRegistry Registry(Dictionary<string, string?> settings) =>
        IdentityProviderRegistry.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

    [Fact]
    public void Entra_ID_derives_issuers_audiences_and_scopes_from_the_tenant_and_client()
    {
        var provider = IdentityProvider.From("Entra", new IdentityProviderOptions
        {
            Kind = IdentityProviderKind.Entra,
            TenantId = Tenant,
            ClientId = Client,
        });

        Assert.Equal("entra", provider.Name);
        Assert.Equal("flock-entra", provider.Scheme);
        Assert.Equal($"https://login.microsoftonline.com/{Tenant}/v2.0", provider.Issuer);
        Assert.Equal([provider.Issuer, $"https://sts.windows.net/{Tenant}/"], provider.ValidIssuers);
        Assert.Equal([Client, $"api://{Client}"], provider.Audiences);
        Assert.Contains($"api://{Client}/access_as_user", provider.Scopes);
        Assert.Equal($"https://login.microsoftonline.com/{Tenant}/v2.0/.well-known/openid-configuration", provider.MetadataAddress);
        Assert.Equal("Microsoft Entra ID", provider.DisplayName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("common")]
    [InlineData("organizations")]
    public void Entra_ID_needs_a_single_tenant_id(string? tenant)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => IdentityProvider.From("entra", new IdentityProviderOptions
        {
            Kind = IdentityProviderKind.Entra,
            TenantId = tenant,
            ClientId = Client,
        }));

        Assert.Contains("TenantId", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Keycloak_keeps_its_public_authority_as_issuer_and_can_fetch_metadata_elsewhere()
    {
        var provider = IdentityProvider.From("keycloak", new IdentityProviderOptions
        {
            Kind = IdentityProviderKind.Keycloak,
            Authority = "http://localhost:8081/realms/flock/",
            MetadataAddress = "http://keycloak:8080/realms/flock",
            ClientId = "flock-web",
            Audiences = ["flock-api"],
        });

        Assert.Equal("http://localhost:8081/realms/flock", provider.Issuer);
        Assert.Equal("http://keycloak:8080/realms/flock/.well-known/openid-configuration", provider.MetadataAddress);
        Assert.Equal(["openid", "profile", "email"], provider.Scopes);
    }

    [Fact]
    public void A_provider_without_an_audience_stops_startup()
    {
        Assert.Throws<InvalidOperationException>(() => IdentityProvider.From("keycloak", new IdentityProviderOptions
        {
            Kind = IdentityProviderKind.Keycloak,
            Authority = "https://id.example.com/realms/flock",
            ClientId = "flock-web",
        }));
    }

    [Fact]
    public void Mapping_to_something_that_is_not_a_flock_role_stops_startup()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => IdentityProvider.From("oidc", new IdentityProviderOptions
        {
            Authority = "https://id.example.com",
            ClientId = "flock-web",
            Audiences = ["flock-api"],
            RoleMap = { ["Admins"] = "superuser" },
        }));

        Assert.Contains("superuser", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Providers_are_read_from_configuration_and_found_by_issuer()
    {
        var registry = Registry(new()
        {
            ["Identity:Providers:keycloak:Kind"] = "Keycloak",
            ["Identity:Providers:keycloak:Authority"] = "https://id.example.com/realms/flock",
            ["Identity:Providers:keycloak:ClientId"] = "flock-web",
            ["Identity:Providers:keycloak:Audiences:0"] = "flock-api",
            ["Identity:Providers:entra:Kind"] = "Entra",
            ["Identity:Providers:entra:TenantId"] = Tenant,
            ["Identity:Providers:entra:ClientId"] = Client,
            ["Identity:Providers:entra:RoleMap:Flock.Reviewers"] = FlockRoles.TeamLead,
        });

        Assert.Equal(2, registry.All.Count);
        Assert.Equal("keycloak", registry.FindByIssuer("https://id.example.com/realms/flock/")?.Name);
        Assert.Equal("entra", registry.FindByIssuer($"https://sts.windows.net/{Tenant}/")?.Name);
        Assert.Null(registry.FindByIssuer("https://login.microsoftonline.com/someone-else/v2.0"));
        Assert.Null(registry.FindByIssuer(null));
    }

    [Fact]
    public void No_providers_configured_means_nobody_can_sign_in()
    {
        var registry = Registry([]);

        Assert.Empty(registry.All);
        Assert.Null(registry.FindByIssuer("https://id.example.com"));
    }

    [Fact]
    public void A_CI_workload_identity_needs_no_client_and_names_a_repository_not_a_person()
    {
        var registry = Registry(new()
        {
            ["Identity:Providers:keycloak:Kind"] = "Keycloak",
            ["Identity:Providers:keycloak:Authority"] = "https://id.example.com/realms/flock",
            ["Identity:Providers:keycloak:ClientId"] = "flock-web",
            ["Identity:Providers:keycloak:Audiences:0"] = "flock-api",
            ["Identity:Providers:github:Kind"] = "Workload",
            ["Identity:Providers:github:Authority"] = "https://token.actions.githubusercontent.com",
            ["Identity:Providers:github:Audiences:0"] = "https://flock.example.com",
        });

        var github = registry.FindByIssuer("https://token.actions.githubusercontent.com")!;
        Assert.Equal(IdentityProviderKind.Workload, github.Kind);
        Assert.Equal("repository", github.RepositoryClaim);
        Assert.Equal("github.com/", github.RepositoryPrefix);

        // People never sign in with it: it isn't offered on the sign-in page, and provisioning ignores it.
        Assert.Equal(["keycloak"], registry.People.Select(p => p.Name));
        Assert.Equal(2, registry.All.Count);
    }

    [Fact]
    public void A_CI_workload_identity_can_not_be_given_roles()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => IdentityProvider.From("github", new IdentityProviderOptions
        {
            Kind = IdentityProviderKind.Workload,
            Authority = "https://token.actions.githubusercontent.com",
            Audiences = ["https://flock.example.com"],
            RoleMap = { ["acme/payments"] = FlockRoles.Admin },
        }));

        Assert.Contains("RoleMap", ex.Message, StringComparison.Ordinal);
    }
}
