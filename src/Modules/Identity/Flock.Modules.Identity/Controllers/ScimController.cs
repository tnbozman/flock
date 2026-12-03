using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Identity.Controllers;

/// <summary>
/// SCIM 2.0 provisioning: an identity provider (Entra ID, Okta) creates, updates and removes the
/// people and teams flock knows. Only a provisioning token gets in; a person's sign-in never does.
/// </summary>
[ApiController]
[Authorize(Policy = FlockPolicies.Provision)]
[Route("scim/v2")]
public sealed class ScimController(IScimService scim) : ControllerBase
{
    [HttpGet("ServiceProviderConfig")]
    public IActionResult ServiceProviderConfig() => Write(scim.ServiceProviderConfig());

    [HttpGet("Users")]
    public async Task<IActionResult> ListUsers([FromQuery] string? filter, [FromQuery] int? startIndex, [FromQuery] int? count, CancellationToken cancellationToken) =>
        Write(await scim.ListUsersAsync(filter, startIndex, count, cancellationToken));

    [HttpGet("Users/{id}")]
    public async Task<IActionResult> GetUser(string id, CancellationToken cancellationToken) =>
        Write(await scim.GetUserAsync(id, cancellationToken));

    [HttpPost("Users")]
    public async Task<IActionResult> CreateUser(CancellationToken cancellationToken) =>
        await BodyAsync(cancellationToken) is { } body ? Write(await scim.CreateUserAsync(body, cancellationToken)) : Invalid();

    [HttpPut("Users/{id}")]
    public async Task<IActionResult> ReplaceUser(string id, CancellationToken cancellationToken) =>
        await BodyAsync(cancellationToken) is { } body ? Write(await scim.ReplaceUserAsync(id, body, cancellationToken)) : Invalid();

    [HttpPatch("Users/{id}")]
    public async Task<IActionResult> PatchUser(string id, CancellationToken cancellationToken) =>
        await BodyAsync(cancellationToken) is { } body ? Write(await scim.PatchUserAsync(id, body, cancellationToken)) : Invalid();

    [HttpDelete("Users/{id}")]
    public async Task<IActionResult> DeleteUser(string id, CancellationToken cancellationToken) =>
        Write(await scim.DeleteUserAsync(id, cancellationToken));

    [HttpGet("Groups")]
    public async Task<IActionResult> ListGroups([FromQuery] string? filter, [FromQuery] int? startIndex, [FromQuery] int? count, [FromQuery] string? excludedAttributes, CancellationToken cancellationToken) =>
        Write(await scim.ListGroupsAsync(filter, startIndex, count, !Excludes(excludedAttributes, "members"), cancellationToken));

    [HttpGet("Groups/{id}")]
    public async Task<IActionResult> GetGroup(string id, [FromQuery] string? excludedAttributes, CancellationToken cancellationToken) =>
        Write(await scim.GetGroupAsync(id, !Excludes(excludedAttributes, "members"), cancellationToken));

    [HttpPost("Groups")]
    public async Task<IActionResult> CreateGroup(CancellationToken cancellationToken) =>
        await BodyAsync(cancellationToken) is { } body ? Write(await scim.CreateGroupAsync(body, cancellationToken)) : Invalid();

    [HttpPut("Groups/{id}")]
    public async Task<IActionResult> ReplaceGroup(string id, CancellationToken cancellationToken) =>
        await BodyAsync(cancellationToken) is { } body ? Write(await scim.ReplaceGroupAsync(id, body, cancellationToken)) : Invalid();

    [HttpPatch("Groups/{id}")]
    public async Task<IActionResult> PatchGroup(string id, CancellationToken cancellationToken) =>
        await BodyAsync(cancellationToken) is { } body ? Write(await scim.PatchGroupAsync(id, body, cancellationToken)) : Invalid();

    [HttpDelete("Groups/{id}")]
    public async Task<IActionResult> DeleteGroup(string id, CancellationToken cancellationToken) =>
        Write(await scim.DeleteGroupAsync(id, cancellationToken));

    private static bool Excludes(string? excluded, string attribute) =>
        excluded?.Split(',', StringSplitOptions.TrimEntries).Contains(attribute, StringComparer.OrdinalIgnoreCase) == true;

    // SCIM sends application/scim+json, which MVC's JSON formatter doesn't take, so the body is read here.
    private async Task<JsonObject?> BodyAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await JsonNode.ParseAsync(Request.Body, cancellationToken: cancellationToken) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ContentResult Invalid() =>
        new()
        {
            StatusCode = 400,
            ContentType = ScimResult.MediaType,
            Content = """{"schemas":["urn:ietf:params:scim:api:messages:2.0:Error"],"status":"400","scimType":"invalidSyntax","detail":"The body isn't a JSON object."}""",
        };

    private IActionResult Write(ScimResult result)
    {
        Response.Headers.CacheControl = "no-store";
        return result.Body is null
            ? StatusCode(result.Status)
            : new ContentResult { StatusCode = result.Status, ContentType = ScimResult.MediaType, Content = result.Body.ToJsonString() };
    }
}
