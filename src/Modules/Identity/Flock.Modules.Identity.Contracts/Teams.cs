using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;

namespace Flock.Modules.Identity.Contracts;

/// <summary>
/// A team: a group of people who own the packages they ask for. Teams come from the identity
/// provider's groups through SCIM provisioning (Entra ID, Okta, Keycloak with a SCIM plugin).
/// </summary>
public sealed record TeamRef(Guid Id, string Name);

/// <summary>The teams a person belongs to. <c>PersonId</c> is a <see cref="PersonRef.Id"/> (provider:subject).</summary>
public sealed record GetTeamsOf(string PersonId) : IRequest<IReadOnlyList<TeamRef>>;

/// <summary>Every team flock knows, by name.</summary>
public sealed record GetTeams : IRequest<IReadOnlyList<TeamRef>>;

/// <summary>The active people in any of <c>TeamIds</c>, once each. Teams that don't exist are ignored.</summary>
public sealed record GetTeamMembers(IReadOnlyList<Guid> TeamIds) : IRequest<IReadOnlyList<PersonRef>>;

/// <summary>Raised when provisioning creates a team.</summary>
public sealed record TeamProvisioned(Guid TeamId, string Name) : IIntegrationEvent
{
    public static string EventType => "flock.identity.team-provisioned.v1";

    public string Subject => TeamId.ToString();
}

/// <summary>Raised when provisioning removes a team. Its tokens were revoked with it.</summary>
public sealed record TeamRemoved(Guid TeamId, string Name, int TokensRevoked) : IIntegrationEvent
{
    public static string EventType => "flock.identity.team-removed.v1";

    public string Subject => TeamId.ToString();
}

/// <summary>
/// Raised when provisioning deactivates or deletes a person: they lost their flock roles, their teams
/// and their tokens.
/// </summary>
public sealed record PersonDeprovisioned(string PersonId, string Name, int TokensRevoked) : IIntegrationEvent
{
    public static string EventType => "flock.identity.person-deprovisioned.v1";

    public string Subject => PersonId;
}
