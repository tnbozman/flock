using System.Text.Json.Serialization;
using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Http;

namespace Flock.Modules.Agents.Controllers;

/// <summary>
/// OAuth 2.0 protected-resource metadata (RFC 9728) for the MCP server: names the identity providers people sign in
/// with, so an MCP client that does OAuth can find where to get a token. Agent and personal tokens need none of it.
/// </summary>
public sealed record ProtectedResourceMetadata(
    [property: JsonPropertyName("resource")] string Resource,
    [property: JsonPropertyName("authorization_servers")] IReadOnlyList<string> AuthorizationServers,
    [property: JsonPropertyName("bearer_methods_supported")] IReadOnlyList<string> BearerMethodsSupported,
    [property: JsonPropertyName("resource_name")] string ResourceName,
    [property: JsonPropertyName("resource_documentation")] string ResourceDocumentation);

internal static class ProtectedResource
{
    public const string Path = "/.well-known/oauth-protected-resource";

    public static async Task<IResult> AnswerAsync(HttpContext context, ISender sender)
    {
        var request = context.Request;
        var servers = await sender.SendAsync(new GetAuthorizationServers(), context.RequestAborted);
        return Results.Json(new ProtectedResourceMetadata(
            $"{request.Scheme}://{request.Host}{request.PathBase}{AgentsEndpoints.McpPath}",
            servers,
            ["header"],
            "flock",
            "https://github.com/tnbozman/flock/blob/main/docs/agents.md"));
    }
}
