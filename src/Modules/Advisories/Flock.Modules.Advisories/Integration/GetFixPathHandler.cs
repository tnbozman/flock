using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Services;

namespace Flock.Modules.Advisories.Integration;

/// <summary>Lets the gate add a fix path to what it tells a developer about a quarantined version.</summary>
internal sealed class GetFixPathHandler(IFixPathService service) : IRequestHandler<GetFixPath, Result<FixPath>>
{
    public Task<Result<FixPath>> HandleAsync(GetFixPath request, CancellationToken cancellationToken) =>
        service.GetAsync(request.Purl, cancellationToken);
}
