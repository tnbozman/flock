using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Identity.Authentication;
using Flock.Modules.Identity.Contracts;

namespace Flock.Modules.Identity.Integration;

internal sealed class GetSignInOriginsHandler(IdentityProviderRegistry registry) : IRequestHandler<GetSignInOrigins, IReadOnlyList<string>>
{
    public Task<IReadOnlyList<string>> HandleAsync(GetSignInOrigins request, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> origins = registry.People
            .Select(p => new Uri(p.Issuer).GetLeftPart(UriPartial.Authority))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Task.FromResult(origins);
    }
}

internal sealed class GetAuthorizationServersHandler(IdentityProviderRegistry registry) : IRequestHandler<GetAuthorizationServers, IReadOnlyList<string>>
{
    public Task<IReadOnlyList<string>> HandleAsync(GetAuthorizationServers request, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> issuers = [.. registry.People.Select(p => p.Issuer).Distinct(StringComparer.Ordinal)];
        return Task.FromResult(issuers);
    }
}
