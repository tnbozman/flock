using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.Modules.Identity.Authentication;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Data;
using Flock.Modules.Identity.Integration;
using Flock.Modules.Identity.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Identity;

/// <summary>
/// Who may tend the flock: sign-in through Keycloak, Microsoft Entra ID or any OpenID Connect
/// provider, and the mapping of their roles and groups to flock roles.
/// </summary>
public sealed class IdentityModule : IModule
{
    public string Name => IdentityDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        var registry = IdentityProviderRegistry.FromConfiguration(configuration);
        services.AddSingleton(registry);
        services.AddSingleton<IProviderClaimsReader, OidcClaimsReader>();
        services.AddSingleton<IProviderClaimsReader, KeycloakClaimsReader>();
        services.AddSingleton<IProviderClaimsReader, EntraClaimsReader>();
        services.AddSingleton<IProviderClaimsReader, WorkloadClaimsReader>();
        services.AddFlockAuthentication(registry);

        services.AddModuleDbContext<IdentityDbContext>(IdentityDbContext.Schema);
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<ISignInService, SignInService>();
        services.AddScoped<IAccessTokenRepository, AccessTokenRepository>();
        services.AddScoped<IAccessTokenService, AccessTokenService>();
        services.AddScoped<ITeamRepository, TeamRepository>();
        services.AddScoped<IProvisioningTokenRepository, ProvisioningTokenRepository>();
        services.AddScoped<ITeamService, TeamService>();
        services.AddScoped<IProvisioningTokenService, ProvisioningTokenService>();
        services.AddScoped<IScimService, ScimService>();
        services.AddRequestHandler<GetSignInOrigins, IReadOnlyList<string>, GetSignInOriginsHandler>();
        services.AddRequestHandler<GetAuthorizationServers, IReadOnlyList<string>, GetAuthorizationServersHandler>();
        services.AddRequestHandler<GetTeamsOf, IReadOnlyList<TeamRef>, GetTeamsOfHandler>();
        services.AddRequestHandler<GetTeams, IReadOnlyList<TeamRef>, GetTeamsHandler>();
        services.AddRequestHandler<GetTeamMembers, IReadOnlyList<PersonRef>, GetTeamMembersHandler>();
    }
}
