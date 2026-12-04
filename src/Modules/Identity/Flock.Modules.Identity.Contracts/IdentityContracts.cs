using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;

namespace Flock.Modules.Identity.Contracts;

/// <summary>Raised the first time a person signs in to flock.</summary>
public sealed record UserRegistered(Guid UserId, string Provider, string DisplayName) : IIntegrationEvent
{
    public static string EventType => "flock.identity.user-registered.v1";

    public string Subject => UserId.ToString();
}

/// <summary>
/// Asks for the origins of the configured identity providers, so the host can allow the
/// web app to reach them in its Content-Security-Policy.
/// </summary>
public sealed record GetSignInOrigins : IRequest<IReadOnlyList<string>>;

/// <summary>
/// Asks for the issuers of the identity providers people sign in with, so the MCP server can name them as its
/// authorization servers in its protected-resource metadata (RFC 9728).
/// </summary>
public sealed record GetAuthorizationServers : IRequest<IReadOnlyList<string>>;
