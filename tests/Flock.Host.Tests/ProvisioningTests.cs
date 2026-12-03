using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>A host whose provisioned people sign in with Entra ID, and a live provisioning token.</summary>
public sealed class ProvisioningFixture : IAsyncLifetime
{
    public FlockHostFactory Host { get; } = new();

    public string ScimToken { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        Host.Settings["Identity:Scim:Provider"] = "entra";
        _ = Host.Server;
        await Host.RecordAsync("nuget", "microsoft.bcl.hashcode", "6.0.0", PackageState.Approved, RecordedUpstream.HashCode600Integrity);
        var keeper = Host.CreateClient(TestTokens.Keycloak("keeper", "flock.super-admin"));
        var created = await keeper.PostAsJsonAsync(new Uri("/api/v1/provisioning/tokens", UriKind.Relative), new { name = "Entra ID provisioning", days = 365 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        ScimToken = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    public Task DisposeAsync()
    {
        Host.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Sprint 7: SCIM provisioning in the shape Microsoft Entra ID's provisioning service speaks (there is
/// no Entra ID licence to test against, so these requests are copied from its documented behaviour).
/// A group added in Entra ID appears as a team with working tokens; a person deactivated there loses
/// their roles, teams and tokens in flock.
/// </summary>
public sealed class ProvisioningTests(ProvisioningFixture fixture) : IClassFixture<ProvisioningFixture>
{
    private const string Scim = "application/scim+json";

    private HttpClient Entra()
    {
        var client = fixture.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", fixture.ScimToken);
        return client;
    }

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static StringContent Body(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, Scim);

    private static async Task<JsonObject> Read(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"expected {status}, got {response.StatusCode}: {text}");
        return (JsonObject)JsonNode.Parse(text)!;
    }

    /// <summary>What Entra ID posts for a new user with its default mappings, objectId mapped to externalId.</summary>
    private static JsonObject EntraUser(string objectId, string upn) => new()
    {
        ["schemas"] = new JsonArray("urn:ietf:params:scim:schemas:core:2.0:User", "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User"),
        ["externalId"] = objectId,
        ["userName"] = upn,
        ["active"] = true,
        ["displayName"] = "Ana Lima",
        ["emails"] = new JsonArray(new JsonObject { ["primary"] = true, ["type"] = "work", ["value"] = upn }),
        ["meta"] = new JsonObject { ["resourceType"] = "User" },
        ["name"] = new JsonObject { ["formatted"] = "Ana Lima", ["familyName"] = "Lima", ["givenName"] = "Ana" },
        ["title"] = "Engineer",
    };

    private static JsonObject Patch(params JsonObject[] operations) => new()
    {
        ["schemas"] = new JsonArray("urn:ietf:params:scim:api:messages:2.0:PatchOp"),
        ["Operations"] = new JsonArray([.. operations]),
    };

    private async Task<string> ProvisionUserAsync(string objectId, string upn)
    {
        var created = await Read(await Entra().PostAsync(Path("/scim/v2/Users"), Body(EntraUser(objectId, upn))), HttpStatusCode.Created);
        return created["id"]!.GetValue<string>();
    }

    private async Task<string> ProvisionGroupAsync(string name, params string[] members)
    {
        var group = new JsonObject
        {
            ["schemas"] = new JsonArray("urn:ietf:params:scim:schemas:core:2.0:Group"),
            ["externalId"] = Guid.NewGuid().ToString(),
            ["displayName"] = name,
            ["members"] = new JsonArray([.. members.Select(m => (JsonNode)new JsonObject { ["value"] = m })]),
        };
        var created = await Read(await Entra().PostAsync(Path("/scim/v2/Groups"), Body(group)), HttpStatusCode.Created);
        return created["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task Only_a_provisioning_token_reaches_scim()
    {
        var anonymous = fixture.Host.CreateClient();
        var keeper = fixture.Host.CreateClient(TestTokens.Keycloak("keeper", "flock.super-admin"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Path("/scim/v2/Users"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await keeper.GetAsync(Path("/scim/v2/Users"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Entra().GetAsync(Path("/scim/v2/Users"))).StatusCode);
    }

    [Fact]
    public async Task A_provisioning_token_can_do_nothing_else()
    {
        var client = Entra();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Path("/api/v1/me"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Path("/api/v1/teams"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Path("/nuget/v3/index.json"))).StatusCode);
    }

    [Theory]
    [InlineData("flock.admin")]
    [InlineData("flock.team-lead")]
    [InlineData("flock.cyber-lead")]
    public async Task Only_super_admins_hold_provisioning_tokens(string role)
    {
        var client = fixture.Host.CreateClient(TestTokens.Keycloak("someone", role));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Path("/api/v1/provisioning/tokens"), new { name = "x", days = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Path("/api/v1/provisioning/tokens"))).StatusCode);
    }

    [Fact]
    public async Task A_revoked_provisioning_token_is_shut_out()
    {
        var keeper = fixture.Host.CreateClient(TestTokens.Keycloak("keeper", "flock.super-admin"));
        var created = await (await keeper.PostAsJsonAsync(Path("/api/v1/provisioning/tokens"), new { name = "short-lived", days = 1 })).Content.ReadFromJsonAsync<JsonElement>();
        var client = fixture.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/scim/v2/Groups"))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await keeper.DeleteAsync(Path($"/api/v1/provisioning/tokens/{created.GetProperty("id").GetString()}"))).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Path("/scim/v2/Groups"))).StatusCode);
    }

    [Fact]
    public async Task Entra_finds_people_by_user_name_before_creating_them()
    {
        var objectId = Guid.NewGuid().ToString();
        var upn = $"ana.{objectId[..6]}@contoso.example";

        var before = await Read(await Entra().GetAsync(Path($"/scim/v2/Users?filter=userName+eq+%22{Uri.EscapeDataString(upn)}%22")), HttpStatusCode.OK);
        Assert.Equal(0, before["totalResults"]!.GetValue<int>());

        var id = await ProvisionUserAsync(objectId, upn);

        var after = await Read(await Entra().GetAsync(Path($"/scim/v2/Users?filter=userName+eq+%22{Uri.EscapeDataString(upn.ToUpperInvariant())}%22")), HttpStatusCode.OK);
        var found = Assert.Single(after["Resources"]!.AsArray())!;
        Assert.Equal(id, found["id"]!.GetValue<string>());
        Assert.Equal(objectId, found["externalId"]!.GetValue<string>());
        Assert.True(found["active"]!.GetValue<bool>());
        var duplicate = await Entra().PostAsync(Path("/scim/v2/Users"), Body(EntraUser(objectId, upn)));
        Assert.Equal("uniqueness", (await Read(duplicate, HttpStatusCode.Conflict))["scimType"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_group_added_in_entra_appears_as_a_team_with_working_tokens()
    {
        var objectId = Guid.NewGuid().ToString();
        var person = await ProvisionUserAsync(objectId, $"dev.{objectId[..6]}@contoso.example");
        var name = $"Payments {objectId[..6]}";

        var team = await ProvisionGroupAsync(name, person);

        // Entra looks the group up by name, without members, before it patches it.
        var lookup = await Read(await Entra().GetAsync(Path($"/scim/v2/Groups?excludedAttributes=members&filter=displayName+eq+%22{Uri.EscapeDataString(name)}%22")), HttpStatusCode.OK);
        var found = Assert.Single(lookup["Resources"]!.AsArray())!;
        Assert.Null(found["members"]);

        // The person signs in with Entra ID and sees their team.
        var developer = fixture.Host.CreateClient(TestTokens.Entra(objectId, ["flock.developer"]));
        var me = await developer.GetFromJsonAsync<JsonElement>(Path("/api/v1/me"));
        Assert.Contains(me.GetProperty("teams").EnumerateArray(), t => t.GetProperty("name").GetString() == name);
        var teams = await developer.GetFromJsonAsync<JsonElement>(Path("/api/v1/teams"));
        Assert.Contains(teams.EnumerateArray(), t => t.GetProperty("id").GetString() == team && t.GetProperty("members").GetInt32() == 1);

        // A team token for CI, made by someone in the team, installs from the flock.
        var created = await developer.PostAsJsonAsync(Path($"/api/v1/teams/{team}/tokens"), new { name = "payments CI", days = 30 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ci = fixture.Host.CreateClient();
        ci.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"ci:{(await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()}")));
        Assert.Equal(HttpStatusCode.OK, (await ci.GetAsync(Path("/nuget/v3-flatcontainer/microsoft.bcl.hashcode/index.json"))).StatusCode);

        // Someone outside the team can't make one.
        var outsider = fixture.Host.CreateClient(TestTokens.Keycloak("outsider", "flock.developer"));
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.PostAsJsonAsync(Path($"/api/v1/teams/{team}/tokens"), new { name = "x", days = 1 })).StatusCode);

        // The group is deleted in Entra ID: the team goes, and its tokens with it.
        Assert.Equal(HttpStatusCode.NoContent, (await Entra().DeleteAsync(Path($"/scim/v2/Groups/{team}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ci.GetAsync(Path("/nuget/v3-flatcontainer/microsoft.bcl.hashcode/index.json"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await developer.GetAsync(Path($"/api/v1/teams/{team}"))).StatusCode);
    }

    [Fact]
    public async Task Entra_patches_members_in_and_out()
    {
        var a = await ProvisionUserAsync(Guid.NewGuid().ToString(), $"a.{Guid.NewGuid():N}@contoso.example");
        var b = await ProvisionUserAsync(Guid.NewGuid().ToString(), $"b.{Guid.NewGuid():N}@contoso.example");
        var team = await ProvisionGroupAsync($"Platform {Guid.NewGuid():N}");

        await Read(await Entra().PatchAsync(Path($"/scim/v2/Groups/{team}"), Body(Patch(
            new JsonObject { ["op"] = "Add", ["path"] = "members", ["value"] = new JsonArray(new JsonObject { ["value"] = a }, new JsonObject { ["value"] = b }) }))), HttpStatusCode.OK);
        var patched = await Read(await Entra().PatchAsync(Path($"/scim/v2/Groups/{team}"), Body(Patch(
            new JsonObject { ["op"] = "Remove", ["path"] = $"members[value eq \"{a}\"]" },
            new JsonObject { ["op"] = "Replace", ["path"] = "displayName", ["value"] = "Platform (renamed)" }))), HttpStatusCode.OK);

        Assert.Equal([b], patched["members"]!.AsArray().Select(m => m!["value"]!.GetValue<string>()));
        Assert.Equal("Platform (renamed)", patched["displayName"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_person_deactivated_in_entra_loses_roles_teams_and_tokens()
    {
        var objectId = Guid.NewGuid().ToString();
        var person = await ProvisionUserAsync(objectId, $"leaver.{objectId[..6]}@contoso.example");
        var team = await ProvisionGroupAsync($"Leavers {objectId[..6]}", person);
        var developer = fixture.Host.CreateClient(TestTokens.Entra(objectId, ["flock.developer"]));
        var token = (await (await developer.PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "laptop", days = 30 })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        var laptop = fixture.Host.CreateClient();
        laptop.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync(Path("/nuget/v3/index.json"))).StatusCode);

        // Entra ID soft-deletes with a PATCH, sending the boolean as a string.
        var patched = await Read(await Entra().PatchAsync(Path($"/scim/v2/Users/{person}"), Body(Patch(
            new JsonObject { ["op"] = "Replace", ["path"] = "active", ["value"] = "False" }))), HttpStatusCode.OK);

        Assert.False(patched["active"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.GetAsync(Path("/nuget/v3/index.json"))).StatusCode);
        var me = await developer.GetFromJsonAsync<JsonElement>(Path("/api/v1/me"));
        Assert.Empty(me.GetProperty("roles").EnumerateArray());
        Assert.Empty(me.GetProperty("teams").EnumerateArray());
        Assert.Contains(me.GetProperty("warnings").EnumerateArray(), w => w.GetString() == "identity.deprovisioned");
        Assert.Equal(HttpStatusCode.Forbidden, (await developer.GetAsync(Path("/api/v1/teams"))).StatusCode);
        var members = await Read(await Entra().GetAsync(Path($"/scim/v2/Groups/{team}")), HttpStatusCode.OK);
        Assert.Empty(members["members"]!.AsArray());

        // Reactivated, the roles the provider sends count again.
        await Read(await Entra().PatchAsync(Path($"/scim/v2/Users/{person}"), Body(Patch(
            new JsonObject { ["op"] = "Replace", ["value"] = new JsonObject { ["active"] = true } }))), HttpStatusCode.OK);
        me = await developer.GetFromJsonAsync<JsonElement>(Path("/api/v1/me"));
        Assert.Equal(["flock.developer"], me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task A_person_deleted_in_entra_is_no_longer_provisioned()
    {
        var person = await ProvisionUserAsync(Guid.NewGuid().ToString(), $"gone.{Guid.NewGuid():N}@contoso.example");

        Assert.Equal(HttpStatusCode.NoContent, (await Entra().DeleteAsync(Path($"/scim/v2/Users/{person}"))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await Entra().GetAsync(Path($"/scim/v2/Users/{person}"))).StatusCode);
    }

    [Fact]
    public async Task Unsupported_filters_are_refused_the_scim_way()
    {
        var refused = await Read(await Entra().GetAsync(Path("/scim/v2/Users?filter=title+co+%22eng%22")), HttpStatusCode.BadRequest);

        Assert.Equal("invalidFilter", refused["scimType"]!.GetValue<string>());
        Assert.Equal("400", refused["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Admins_see_how_provisioning_is_set_up()
    {
        var admin = fixture.Host.CreateClient(TestTokens.Keycloak("admin", "flock.admin"));

        var status = await admin.GetFromJsonAsync<JsonElement>(Path("/api/v1/provisioning"));

        Assert.Equal("entra", status.GetProperty("provider").GetString());
        Assert.True(status.GetProperty("configured").GetBoolean());
        Assert.Equal("/scim/v2", status.GetProperty("scimPath").GetString());
        Assert.True(status.GetProperty("liveTokens").GetInt32() >= 1);
    }
}
