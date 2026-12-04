using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Identity.Authentication;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Identity.Services;

/// <summary>Settings under <c>Identity:Scim</c>.</summary>
public sealed class ScimOptions
{
    public const string Section = "Identity:Scim";

    /// <summary>
    /// The sign-in provider (a name under <c>Identity:Providers</c>) the provisioned people sign in with.
    /// Each person's SCIM <c>externalId</c> must be their subject there: for Entra ID, map the user's
    /// <c>objectId</c> to <c>externalId</c>. Not needed when only one provider is configured.
    /// </summary>
    public string? Provider { get; set; }
}

/// <summary>A SCIM answer: the HTTP status and the body (a resource, a list or a SCIM error), if any.</summary>
public sealed record ScimResult(int Status, JsonObject? Body)
{
    public const string MediaType = "application/scim+json";
}

/// <summary>
/// SCIM 2.0 (RFC 7643, 7644) for people and teams, in the shape Microsoft Entra ID's provisioning
/// service speaks: filters on <c>userName</c>, <c>externalId</c> and <c>displayName</c>, PATCH with
/// Entra's capitalised operations, and soft deletes through <c>active</c>.
/// </summary>
public interface IScimService
{
    Task<ScimResult> ListUsersAsync(string? filter, int? startIndex, int? count, CancellationToken cancellationToken);

    Task<ScimResult> GetUserAsync(string id, CancellationToken cancellationToken);

    Task<ScimResult> CreateUserAsync(JsonObject body, CancellationToken cancellationToken);

    Task<ScimResult> ReplaceUserAsync(string id, JsonObject body, CancellationToken cancellationToken);

    Task<ScimResult> PatchUserAsync(string id, JsonObject body, CancellationToken cancellationToken);

    Task<ScimResult> DeleteUserAsync(string id, CancellationToken cancellationToken);

    Task<ScimResult> ListGroupsAsync(string? filter, int? startIndex, int? count, bool withMembers, CancellationToken cancellationToken);

    Task<ScimResult> GetGroupAsync(string id, bool withMembers, CancellationToken cancellationToken);

    Task<ScimResult> CreateGroupAsync(JsonObject body, CancellationToken cancellationToken);

    Task<ScimResult> ReplaceGroupAsync(string id, JsonObject body, CancellationToken cancellationToken);

    Task<ScimResult> PatchGroupAsync(string id, JsonObject body, CancellationToken cancellationToken);

    Task<ScimResult> DeleteGroupAsync(string id, CancellationToken cancellationToken);

    ScimResult ServiceProviderConfig();
}

internal sealed partial class ScimService(
    IUserRepository users,
    ITeamRepository teams,
    IAccessTokenRepository tokens,
    IdentityProviderRegistry registry,
    IConfiguration configuration,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<ScimService> logger) : IScimService
{
    private const string UserSchema = "urn:ietf:params:scim:schemas:core:2.0:User";
    private const string GroupSchema = "urn:ietf:params:scim:schemas:core:2.0:Group";
    private const string ListSchema = "urn:ietf:params:scim:api:messages:2.0:ListResponse";
    private const string ErrorSchema = "urn:ietf:params:scim:api:messages:2.0:Error";
    private const string PatchSchema = "urn:ietf:params:scim:api:messages:2.0:PatchOp";
    private const int MaxPage = 200;

    // ---- Users ----

    public async Task<ScimResult> ListUsersAsync(string? filter, int? startIndex, int? count, CancellationToken cancellationToken)
    {
        if (!TryParseFilter(filter, out var attribute, out var value))
        {
            return Error(400, "invalidFilter", "flock filters people on userName, externalId or id with eq, such as userName eq \"ana@example.com\".");
        }

        IReadOnlyList<UserRecord> found = attribute switch
        {
            null => await users.ListProvisionedAsync(null, null, cancellationToken),
            "username" => await users.ListProvisionedAsync(value, null, cancellationToken),
            "externalid" => await users.ListProvisionedAsync(null, value, cancellationToken),
            "id" => Guid.TryParse(value, out var id) && await users.FindAsync(id, cancellationToken) is { ProvisionedAt: not null } one ? [one] : [],
            _ => [],
        };
        if (attribute is not (null or "username" or "externalid" or "id"))
        {
            return Error(400, "invalidFilter", $"flock can't filter people on {attribute}. Use userName, externalId or id.");
        }

        return List(found.Select(UserResource).ToList(), startIndex, count);
    }

    public async Task<ScimResult> GetUserAsync(string id, CancellationToken cancellationToken) =>
        await FindProvisionedAsync(id, cancellationToken) is { } user ? new ScimResult(200, UserResource(user)) : NotFound("person", id);

    public async Task<ScimResult> CreateUserAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Provider() is not { } provider)
        {
            return Error(501, null, "Provisioning isn't set up: set Identity:Scim:Provider to the sign-in provider people are provisioned for.");
        }

        var userName = Text(body, "userName");
        var subject = Text(body, "externalId");
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(subject) || userName.Length > 256 || subject.Length > 256)
        {
            return Error(400, "invalidValue", "A person needs a userName and an externalId (their subject at the sign-in provider; for Entra ID map objectId to externalId).");
        }

        if ((await users.ListProvisionedAsync(userName, null, cancellationToken)).Count > 0)
        {
            return Error(409, "uniqueness", $"{userName} is already provisioned.");
        }

        var now = clock.GetUtcNow();
        var existing = await users.FindAsync(provider, subject, cancellationToken);
        if (existing is { ProvisionedAt: not null })
        {
            return Error(409, "uniqueness", $"The person with externalId {subject} is already provisioned.");
        }

        var user = existing ?? new UserRecord
        {
            Id = Guid.NewGuid(),
            Provider = provider,
            Subject = subject,
            DisplayName = userName,
            FirstSeenAt = now,
            LastSeenAt = now,
        };
        Apply(user, body);
        user.UserName = userName.ToLowerInvariant();
        user.ProvisionedAt = now;
        var wasActive = existing?.Active ?? true;
        user.Active = Bool(body["active"]) ?? true;
        if (existing is null)
        {
            await users.AddAsync(user, cancellationToken);
        }
        else
        {
            await users.SaveAsync(cancellationToken);
        }

        LogUserProvisioned(logger, user.Id, provider);
        if (wasActive && !user.Active)
        {
            await DeprovisionAsync(user, cancellationToken);
        }

        return new ScimResult(201, UserResource(user));
    }

    public async Task<ScimResult> ReplaceUserAsync(string id, JsonObject body, CancellationToken cancellationToken)
    {
        if (await FindProvisionedAsync(id, cancellationToken) is not { } user)
        {
            return NotFound("person", id);
        }

        var wasActive = user.Active;
        Apply(user, body);
        user.UserName = Text(body, "userName")?.ToLowerInvariant() ?? user.UserName;
        user.Active = Bool(body["active"]) ?? true;
        await users.SaveAsync(cancellationToken);
        await ActiveChangedAsync(user, wasActive, cancellationToken);
        return new ScimResult(200, UserResource(user));
    }

    public async Task<ScimResult> PatchUserAsync(string id, JsonObject body, CancellationToken cancellationToken)
    {
        if (await FindProvisionedAsync(id, cancellationToken) is not { } user)
        {
            return NotFound("person", id);
        }

        if (Operations(body) is not { } operations)
        {
            return Error(400, "invalidSyntax", "A PATCH needs PatchOp's Operations.");
        }

        var wasActive = user.Active;
        foreach (var (op, path, value) in operations)
        {
            if (op is not ("add" or "replace" or "remove"))
            {
                return Error(400, "invalidSyntax", $"'{op}' isn't a PATCH operation.");
            }

            // Without a path, the value holds the attributes to set.
            var changes = path is null && value is JsonObject attributes
                ? attributes.Select(a => (Path: a.Key, Value: a.Value)).ToList()
                : [(Path: path ?? string.Empty, Value: value)];
            foreach (var change in changes)
            {
                var name = change.Path.ToLowerInvariant();
                var removing = op == "remove";
                switch (name)
                {
                    case "active":
                        user.Active = !removing && (Bool(change.Value) ?? user.Active);
                        break;
                    case "username":
                        user.UserName = removing ? user.UserName : Scalar(change.Value)?.ToLowerInvariant() ?? user.UserName;
                        break;
                    case "displayname":
                        user.DisplayName = removing ? user.UserName ?? user.DisplayName : Scalar(change.Value) ?? user.DisplayName;
                        break;
                    case "externalid":
                        // The subject ties provisioning to sign-in; it never changes once provisioned.
                        break;
                    default:
                        if (name.StartsWith("emails", StringComparison.Ordinal))
                        {
                            user.Email = removing ? null : Email(change.Value) ?? user.Email;
                        }

                        // Other attributes (name.givenName, title, ...) aren't kept: flock needs none of them.
                        break;
                }
            }
        }

        await users.SaveAsync(cancellationToken);
        await ActiveChangedAsync(user, wasActive, cancellationToken);
        return new ScimResult(200, UserResource(user));
    }

    public async Task<ScimResult> DeleteUserAsync(string id, CancellationToken cancellationToken)
    {
        if (await FindProvisionedAsync(id, cancellationToken) is not { } user)
        {
            return NotFound("person", id);
        }

        // flock keeps the person (decisions name them) but they're no longer provisioned and can't sign in.
        user.Active = false;
        user.ProvisionedAt = null;
        await users.SaveAsync(cancellationToken);
        await DeprovisionAsync(user, cancellationToken);
        return new ScimResult(204, null);
    }

    // ---- Groups (teams) ----

    public async Task<ScimResult> ListGroupsAsync(string? filter, int? startIndex, int? count, bool withMembers, CancellationToken cancellationToken)
    {
        if (!TryParseFilter(filter, out var attribute, out var value) || attribute is not (null or "displayname" or "externalid" or "id"))
        {
            return Error(400, "invalidFilter", "flock filters teams on displayName, externalId or id with eq, such as displayName eq \"Payments\".");
        }

        IReadOnlyList<TeamRecord> found = attribute switch
        {
            "displayname" => await teams.ListAsync(value, null, cancellationToken),
            "externalid" => await teams.ListAsync(null, value, cancellationToken),
            "id" => Guid.TryParse(value, out var id) && await teams.FindAsync(id, cancellationToken) is { } one ? [one] : [],
            _ => await teams.ListAsync(null, null, cancellationToken),
        };
        var resources = new List<JsonObject>();
        foreach (var team in found)
        {
            resources.Add(await GroupResourceAsync(team, withMembers, cancellationToken));
        }

        return List(resources, startIndex, count);
    }

    public async Task<ScimResult> GetGroupAsync(string id, bool withMembers, CancellationToken cancellationToken) =>
        await FindTeamAsync(id, cancellationToken) is { } team ? new ScimResult(200, await GroupResourceAsync(team, withMembers, cancellationToken)) : NotFound("team", id);

    public async Task<ScimResult> CreateGroupAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var name = Text(body, "displayName")?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 256)
        {
            return Error(400, "invalidValue", "A team needs a displayName of up to 256 characters.");
        }

        var externalId = Text(body, "externalId");
        if (externalId is not null && (await teams.ListAsync(null, externalId, cancellationToken)).Count > 0)
        {
            return Error(409, "uniqueness", $"The team with externalId {externalId} is already provisioned.");
        }

        var now = clock.GetUtcNow();
        var team = new TeamRecord { Id = Guid.NewGuid(), DisplayName = name, ExternalId = externalId, CreatedAt = now, UpdatedAt = now };
        await teams.AddAsync(team, cancellationToken);
        await teams.AddMembersAsync(team.Id, MemberIds(body["members"]), cancellationToken);
        LogTeamProvisioned(logger, team.Id, name);
        await events.PublishAsync(SignInService.EventSource, new TeamProvisioned(team.Id, name), cancellationToken);
        return new ScimResult(201, await GroupResourceAsync(team, true, cancellationToken));
    }

    public async Task<ScimResult> ReplaceGroupAsync(string id, JsonObject body, CancellationToken cancellationToken)
    {
        if (await FindTeamAsync(id, cancellationToken) is not { } team)
        {
            return NotFound("team", id);
        }

        team.DisplayName = Text(body, "displayName")?.Trim() is { Length: > 0 and <= 256 } name ? name : team.DisplayName;
        team.UpdatedAt = clock.GetUtcNow();
        await teams.SaveAsync(cancellationToken);
        await teams.SetMembersAsync(team.Id, MemberIds(body["members"]), cancellationToken);
        return new ScimResult(200, await GroupResourceAsync(team, true, cancellationToken));
    }

    public async Task<ScimResult> PatchGroupAsync(string id, JsonObject body, CancellationToken cancellationToken)
    {
        if (await FindTeamAsync(id, cancellationToken) is not { } team)
        {
            return NotFound("team", id);
        }

        if (Operations(body) is not { } operations)
        {
            return Error(400, "invalidSyntax", "A PATCH needs PatchOp's Operations.");
        }

        foreach (var (op, path, value) in operations)
        {
            var target = path?.Trim();
            if (target is null && value is JsonObject attributes)
            {
                if (Scalar(attributes["displayName"]) is { Length: > 0 and <= 256 } renamed)
                {
                    team.DisplayName = renamed;
                }

                if (attributes["members"] is { } listed)
                {
                    await ChangeMembersAsync(team.Id, op, MemberIds(listed), cancellationToken);
                }

                continue;
            }

            if (string.Equals(target, "displayName", StringComparison.OrdinalIgnoreCase))
            {
                team.DisplayName = Scalar(value) is { Length: > 0 and <= 256 } renamed ? renamed : team.DisplayName;
            }
            else if (string.Equals(target, "members", StringComparison.OrdinalIgnoreCase))
            {
                await ChangeMembersAsync(team.Id, op, op == "remove" && value is null ? await teams.MemberIdsAsync(team.Id, cancellationToken) : MemberIds(value), cancellationToken);
            }
            else if (target is not null && MemberPath().Match(target) is { Success: true } match && op == "remove")
            {
                if (Guid.TryParse(match.Groups[1].Value, out var member))
                {
                    await teams.RemoveMembersAsync(team.Id, [member], cancellationToken);
                }
            }
            else if (target is not null && !string.Equals(target, "externalId", StringComparison.OrdinalIgnoreCase))
            {
                return Error(400, "invalidPath", $"flock can't change {target} on a team.");
            }
        }

        team.UpdatedAt = clock.GetUtcNow();
        await teams.SaveAsync(cancellationToken);
        return new ScimResult(200, await GroupResourceAsync(team, true, cancellationToken));
    }

    public async Task<ScimResult> DeleteGroupAsync(string id, CancellationToken cancellationToken)
    {
        if (await FindTeamAsync(id, cancellationToken) is not { } team)
        {
            return NotFound("team", id);
        }

        var revoked = await tokens.RevokeAllForTeamAsync(team.Id, clock.GetUtcNow(), cancellationToken);
        await teams.DeleteAsync(team, cancellationToken);
        LogTeamRemoved(logger, team.Id, team.DisplayName, revoked);
        await events.PublishAsync(SignInService.EventSource, new TeamRemoved(team.Id, team.DisplayName, revoked), cancellationToken);
        return new ScimResult(204, null);
    }

    public ScimResult ServiceProviderConfig() => new(200, new JsonObject
    {
        ["schemas"] = new JsonArray("urn:ietf:params:scim:schemas:core:2.0:ServiceProviderConfig"),
        ["documentationUri"] = "https://github.com/tnbozman/flock/blob/main/docs/provisioning.md",
        ["patch"] = new JsonObject { ["supported"] = true },
        ["bulk"] = new JsonObject { ["supported"] = false, ["maxOperations"] = 0, ["maxPayloadSize"] = 0 },
        ["filter"] = new JsonObject { ["supported"] = true, ["maxResults"] = MaxPage },
        ["changePassword"] = new JsonObject { ["supported"] = false },
        ["sort"] = new JsonObject { ["supported"] = false },
        ["etag"] = new JsonObject { ["supported"] = false },
        ["authenticationSchemes"] = new JsonArray(new JsonObject
        {
            ["type"] = "oauthbearertoken",
            ["name"] = "Provisioning token",
            ["description"] = "A token a super admin creates under Keys and vaults, sent as a bearer token.",
        }),
    });

    // ---- Helpers ----

    private string? Provider() => ResolveProvider(registry, configuration);

    /// <summary>The sign-in provider provisioned people belong to, or null when that isn't clear.</summary>
    internal static string? ResolveProvider(IdentityProviderRegistry registry, IConfiguration configuration)
    {
        var configured = configuration[$"{ScimOptions.Section}:Provider"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return registry.People.FirstOrDefault(p => string.Equals(p.Name, configured, StringComparison.OrdinalIgnoreCase))?.Name;
        }

        return registry.People.Count == 1 ? registry.People[0].Name : null;
    }

    private async Task<UserRecord?> FindProvisionedAsync(string id, CancellationToken cancellationToken) =>
        Guid.TryParse(id, out var guid) && await users.FindAsync(guid, cancellationToken) is { ProvisionedAt: not null } user ? user : null;

    private async Task<TeamRecord?> FindTeamAsync(string id, CancellationToken cancellationToken) =>
        Guid.TryParse(id, out var guid) ? await teams.FindAsync(guid, cancellationToken) : null;

    private async Task ChangeMembersAsync(Guid teamId, string op, IReadOnlyCollection<Guid> members, CancellationToken cancellationToken)
    {
        switch (op)
        {
            case "add":
                await teams.AddMembersAsync(teamId, members, cancellationToken);
                break;
            case "remove":
                await teams.RemoveMembersAsync(teamId, members, cancellationToken);
                break;
            default:
                await teams.SetMembersAsync(teamId, members, cancellationToken);
                break;
        }
    }

    private async Task ActiveChangedAsync(UserRecord user, bool wasActive, CancellationToken cancellationToken)
    {
        if (wasActive && !user.Active)
        {
            await DeprovisionAsync(user, cancellationToken);
        }
        else if (!wasActive && user.Active)
        {
            LogUserReactivated(logger, user.Id);
        }
    }

    /// <summary>A person leaves: out of every team, every personal token revoked. Sign-in grants them nothing.</summary>
    private async Task DeprovisionAsync(UserRecord user, CancellationToken cancellationToken)
    {
        await teams.RemoveFromAllAsync(user.Id, cancellationToken);
        var revoked = await tokens.RevokeAllAsync(user.Provider, user.Subject, clock.GetUtcNow(), cancellationToken);
        LogUserDeprovisioned(logger, user.Id, revoked);
        await events.PublishAsync(SignInService.EventSource, new PersonDeprovisioned($"{user.Provider}:{user.Subject}", user.DisplayName, revoked), cancellationToken);
    }

    private static void Apply(UserRecord user, JsonObject body)
    {
        if (Text(body, "displayName") is { Length: > 0 and <= 256 } display)
        {
            user.DisplayName = display;
        }
        else if (body["name"]?["formatted"] is JsonValue formatted && formatted.TryGetValue<string>(out var full) && full.Length is > 0 and <= 256)
        {
            user.DisplayName = full;
        }

        user.Email = Email(body["emails"]) ?? user.Email;
    }

    private static string? Email(JsonNode? node) => node switch
    {
        JsonArray emails => emails.OfType<JsonObject>().OrderByDescending(e => Bool(e["primary"]) == true).Select(e => Scalar(e["value"])).FirstOrDefault(v => v is { Length: > 0 and <= 320 }),
        JsonValue => Scalar(node) is { Length: > 0 and <= 320 } v ? v : null,
        _ => null,
    };

    private static IReadOnlyCollection<Guid> MemberIds(JsonNode? node) =>
        [.. (node as JsonArray ?? [])
            .Select(m => m is JsonObject o ? Scalar(o["value"]) : Scalar(m))
            .Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .Distinct()];

    private static List<(string Op, string? Path, JsonNode? Value)>? Operations(JsonObject body)
    {
        if (body["Operations"] is not JsonArray operations)
        {
            return null;
        }

        return [.. operations.OfType<JsonObject>().Select(o => ((Scalar(o["op"]) ?? string.Empty).ToLowerInvariant(), Scalar(o["path"]), o["value"]))];
    }

    private static string? Text(JsonObject body, string name) =>
        body.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value is { } node ? Scalar(node) : null;

    private static string? Scalar(JsonNode? node) => node switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number => v.ToJsonString(),
        JsonArray { Count: > 0 } a => Scalar(a[0] is JsonObject o ? o["value"] : a[0]),
        _ => null,
    };

    /// <summary>Entra ID sends booleans as strings ("False") in some PATCH requests.</summary>
    private static bool? Bool(JsonNode? node) => node switch
    {
        JsonValue v when v.GetValueKind() is JsonValueKind.True => true,
        JsonValue v when v.GetValueKind() is JsonValueKind.False => false,
        JsonValue v when v.GetValueKind() is JsonValueKind.String && bool.TryParse(v.GetValue<string>(), out var b) => b,
        _ => null,
    };

    private static bool TryParseFilter(string? filter, out string? attribute, out string? value)
    {
        attribute = null;
        value = null;
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        var match = FilterPattern().Match(filter.Trim());
        if (!match.Success)
        {
            return false;
        }

        attribute = match.Groups["attr"].Value.ToLowerInvariant();
        value = match.Groups["value"].Value.Replace("\\\"", "\"", StringComparison.Ordinal);
        return true;
    }

    private static JsonObject UserResource(UserRecord user)
    {
        var resource = new JsonObject
        {
            ["schemas"] = new JsonArray(UserSchema),
            ["id"] = user.Id.ToString(),
            ["externalId"] = user.Subject,
            ["userName"] = user.UserName ?? user.Email ?? user.Subject,
            ["displayName"] = user.DisplayName,
            ["active"] = user.Active,
            ["meta"] = Meta("User", $"Users/{user.Id}", user.ProvisionedAt ?? user.FirstSeenAt, user.LastSeenAt),
        };
        if (user.Email is not null)
        {
            resource["emails"] = new JsonArray(new JsonObject { ["value"] = user.Email, ["type"] = "work", ["primary"] = true });
        }

        return resource;
    }

    private async Task<JsonObject> GroupResourceAsync(TeamRecord team, bool withMembers, CancellationToken cancellationToken)
    {
        var resource = new JsonObject
        {
            ["schemas"] = new JsonArray(GroupSchema),
            ["id"] = team.Id.ToString(),
            ["displayName"] = team.DisplayName,
            ["meta"] = Meta("Group", $"Groups/{team.Id}", team.CreatedAt, team.UpdatedAt),
        };
        if (team.ExternalId is not null)
        {
            resource["externalId"] = team.ExternalId;
        }

        if (withMembers)
        {
            var members = await teams.MembersAsync([team.Id], cancellationToken);
            resource["members"] = new JsonArray([.. members.Select(m => (JsonNode)new JsonObject { ["value"] = m.Id.ToString(), ["display"] = m.DisplayName })]);
        }

        return resource;
    }

    private static JsonObject Meta(string type, string location, DateTimeOffset created, DateTimeOffset modified) => new()
    {
        ["resourceType"] = type,
        ["created"] = created.ToString("O", CultureInfo.InvariantCulture),
        ["lastModified"] = (modified > created ? modified : created).ToString("O", CultureInfo.InvariantCulture),
        ["location"] = $"/scim/v2/{location}",
    };

    private static ScimResult List(List<JsonObject> all, int? startIndex, int? count)
    {
        var start = Math.Max(1, startIndex ?? 1);
        var take = Math.Clamp(count ?? MaxPage, 0, MaxPage);
        var page = all.Skip(start - 1).Take(take).ToList();
        return new ScimResult(200, new JsonObject
        {
            ["schemas"] = new JsonArray(ListSchema),
            ["totalResults"] = all.Count,
            ["startIndex"] = start,
            ["itemsPerPage"] = page.Count,
            ["Resources"] = new JsonArray([.. page.Select(r => (JsonNode)r)]),
        });
    }

    private static ScimResult NotFound(string what, string id) => Error(404, null, $"No {what} {id} is provisioned in flock.");

    private static ScimResult Error(int status, string? scimType, string detail)
    {
        var body = new JsonObject
        {
            ["schemas"] = new JsonArray(ErrorSchema),
            ["status"] = status.ToString(CultureInfo.InvariantCulture),
            ["detail"] = detail,
        };
        if (scimType is not null)
        {
            body["scimType"] = scimType;
        }

        return new ScimResult(status, body);
    }

    [GeneratedRegex("""^(?<attr>[A-Za-z.]+)\s+eq\s+"(?<value>(?:[^"\\]|\\.)*)"$""", RegexOptions.IgnoreCase)]
    private static partial Regex FilterPattern();

    [GeneratedRegex("""^members\[\s*value\s+eq\s+"([^"]+)"\s*\]$""", RegexOptions.IgnoreCase)]
    private static partial Regex MemberPath();

    [LoggerMessage(EventId = 4010, Level = LogLevel.Information, Message = "Provisioned person {UserId} for sign-in with {Provider}")]
    private static partial void LogUserProvisioned(ILogger logger, Guid userId, string provider);

    [LoggerMessage(EventId = 4011, Level = LogLevel.Warning, Message = "Deprovisioned person {UserId}: removed from their teams and {Revoked} tokens revoked")]
    private static partial void LogUserDeprovisioned(ILogger logger, Guid userId, int revoked);

    [LoggerMessage(EventId = 4012, Level = LogLevel.Information, Message = "Person {UserId} reactivated by provisioning")]
    private static partial void LogUserReactivated(ILogger logger, Guid userId);

    [LoggerMessage(EventId = 4013, Level = LogLevel.Information, Message = "Provisioned team {TeamId} ({Name})")]
    private static partial void LogTeamProvisioned(ILogger logger, Guid teamId, string name);

    [LoggerMessage(EventId = 4014, Level = LogLevel.Warning, Message = "Removed team {TeamId} ({Name}); {Revoked} team tokens revoked")]
    private static partial void LogTeamRemoved(ILogger logger, Guid teamId, string name, int revoked);
}
