using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Flock.Host.Tests;

/// <summary>
/// Sign-in through the real host, with tokens shaped like Keycloak's and Microsoft Entra ID's.
/// The Entra ID cases are the contract flock holds to without a tenant to test against.
/// </summary>
public sealed class SignInTests(FlockHostFactory factory) : IClassFixture<FlockHostFactory>
{
    private const string Status = "/api/v1/status?purl=pkg:npm/left-pad@1.3.0";

    private async Task<JsonElement> Me(string token)
    {
        var response = await factory.CreateClient(token).GetAsync(new Uri("/api/v1/me", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Roles(JsonElement me) =>
        [.. me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!)];

    [Fact]
    public async Task The_web_app_can_list_sign_in_options_without_signing_in()
    {
        var providers = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/v1/auth/providers");

        var names = providers.EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
        Assert.Equal(["entra", "keycloak"], names);
        var entra = providers.EnumerateArray().Single(p => p.GetProperty("name").GetString() == "entra");
        Assert.Equal(TestTokens.EntraIssuerV2, entra.GetProperty("authority").GetString());
        Assert.Equal(TestTokens.EntraClient, entra.GetProperty("clientId").GetString());
    }

    [Fact]
    public async Task Everything_else_is_denied_without_a_token()
    {
        var client = factory.CreateClient();

        var status = await client.GetAsync(new Uri(Status, UriKind.Relative));
        var me = await client.GetAsync(new Uri("/api/v1/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, status.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        Assert.Equal("Bearer", status.Headers.WwwAuthenticate.Single().Scheme);
    }

    [Fact]
    public async Task Keycloak_realm_roles_become_flock_roles()
    {
        var me = await Me(TestTokens.Keycloak("alice", "flock.reader", "flock.team-lead", "offline_access"));

        Assert.Equal("keycloak", me.GetProperty("provider").GetString());
        Assert.Equal("Keycloak alice", me.GetProperty("displayName").GetString());
        Assert.Equal(["flock.reader", "flock.team-lead"], Roles(me));
    }

    [Theory]
    [InlineData("flock.super-admin", "flock.administer,flock.audit,flock.count,flock.evidence,flock.manage-secrets,flock.read,flock.sbom.write")]
    [InlineData("flock.admin", "flock.administer,flock.audit,flock.count,flock.evidence,flock.read,flock.sbom.write")]
    [InlineData("flock.team-lead", "flock.note,flock.read,flock.request,flock.review,flock.sbom.write")]
    [InlineData("flock.cyber-lead", "flock.assess,flock.audit,flock.count,flock.evidence,flock.note,flock.read")]
    [InlineData("flock.developer", "flock.note,flock.read,flock.request")]
    public async Task Each_of_the_five_roles_signs_in_from_either_provider_with_its_permissions(string role, string permissions)
    {
        var keycloak = await Me(TestTokens.Keycloak("kc-" + role, role));
        var entra = await Me(TestTokens.Entra(Guid.NewGuid().ToString(), appRoles: [role]));

        foreach (var me in new[] { keycloak, entra })
        {
            Assert.Equal([role], Roles(me));
            Assert.Equal(permissions.Split(','), me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        }
    }

    [Fact]
    public async Task A_super_admin_alone_can_neither_request_nor_review()
    {
        var client = factory.CreateClient(TestTokens.Keycloak("root", "flock.super-admin"));

        var queue = await client.GetAsync(new Uri("/api/v1/review/queue", UriKind.Relative));
        var request = await client.PostAsJsonAsync("/api/v1/requests", new { ecosystem = "npm", project = "x", justification = "y", lockfile = "{}" });

        Assert.Equal(HttpStatusCode.Forbidden, queue.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, request.StatusCode);
    }

    [Fact]
    public async Task Signing_in_twice_is_the_same_person()
    {
        var first = await Me(TestTokens.Keycloak("repeat", "flock.reader"));
        var second = await Me(TestTokens.Keycloak("repeat", "flock.reader"));

        Assert.Equal(first.GetProperty("id").GetString(), second.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Signed_in_without_a_role_you_see_yourself_and_nothing_else()
    {
        var token = TestTokens.Keycloak("newcomer");

        var me = await Me(token);
        var status = await factory.CreateClient(token).GetAsync(new Uri(Status, UriKind.Relative));

        Assert.Empty(Roles(me));
        Assert.Equal(HttpStatusCode.Forbidden, status.StatusCode);
    }

    [Fact]
    public async Task Entra_ID_v2_token_maps_app_roles_and_groups()
    {
        var me = await Me(TestTokens.Entra(
            "aaaaaaaa-0000-4000-8000-000000000001",
            appRoles: ["flock.reader"],
            groups: [TestTokens.EntraReviewersGroup, "some-other-group"]));

        Assert.Equal("entra", me.GetProperty("provider").GetString());
        Assert.Equal(["flock.reader", "flock.team-lead"], Roles(me));
        Assert.Empty(me.GetProperty("warnings").EnumerateArray());
    }

    [Fact]
    public async Task Entra_ID_v1_token_is_accepted_for_the_same_tenant()
    {
        var token = TestTokens.Entra(
            "aaaaaaaa-0000-4000-8000-000000000002",
            appRoles: ["Flock.Reviewer"],
            issuer: TestTokens.EntraIssuerV1,
            audience: $"api://{TestTokens.EntraClient}");

        Assert.Equal(["flock.team-lead"], Roles(await Me(token)));
    }

    [Fact]
    public async Task Entra_ID_groups_overage_is_reported_to_the_person()
    {
        var me = await Me(TestTokens.Entra("aaaaaaaa-0000-4000-8000-000000000003", appRoles: [], groupsOverage: true));

        Assert.Empty(Roles(me));
        Assert.Equal(["identity.groups-overage"], me.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
    }

    public static TheoryData<string, string> RejectedTokens() => new()
    {
        { "another Entra ID tenant", TestTokens.Create("https://login.microsoftonline.com/99999999-9999-9999-9999-999999999999/v2.0", TestTokens.EntraClient, new() { ["oid"] = "x", ["roles"] = new[] { "flock.admin" } }) },
        { "another app's audience", TestTokens.Entra("aaaaaaaa-0000-4000-8000-000000000004", ["flock.admin"], audience: "00000003-0000-0000-c000-000000000000") },
        { "a forged signature", TestTokens.Create(TestTokens.KeycloakIssuer, "flock-api", new() { ["sub"] = "mallory", ["realm_access"] = new Dictionary<string, object> { ["roles"] = new[] { "flock.admin" } } }, TestTokens.ForgedKey) },
        { "an expired token", TestTokens.Create(TestTokens.KeycloakIssuer, "flock-api", new() { ["sub"] = "late" }, expires: DateTime.UtcNow.AddMinutes(-5)) },
        { "not a JWT", "not-a-token" },
    };

    [Theory]
    [MemberData(nameof(RejectedTokens))]
    public async Task Untrusted_tokens_are_rejected(string because, string token)
    {
        var response = await factory.CreateClient(token).GetAsync(new Uri("/api/v1/me", UriKind.Relative));

        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{because} should be rejected");
    }
}
