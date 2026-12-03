using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Services;

namespace Flock.Modules.Catalogue.Integration;

/// <summary>Lets the Gateway ask which versions are in the flock, through the mediator.</summary>
internal sealed class GetApprovedVersionsHandler(IPackageStatusService service) : IRequestHandler<GetApprovedVersions, IReadOnlyList<ApprovedVersion>>
{
    public Task<IReadOnlyList<ApprovedVersion>> HandleAsync(GetApprovedVersions request, CancellationToken cancellationToken) =>
        service.GetApprovedVersionsAsync(request.Ecosystem, request.Name, cancellationToken);
}
