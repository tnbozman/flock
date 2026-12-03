using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Services;

namespace Flock.Modules.Catalogue.Integration;

/// <summary>Lets other modules ask for a package's status through the mediator.</summary>
internal sealed class GetPackageStatusHandler(IPackageStatusService service) : IRequestHandler<GetPackageStatus, PackageStatus>
{
    public async Task<PackageStatus> HandleAsync(GetPackageStatus request, CancellationToken cancellationToken)
    {
        var result = await service.GetStatusAsync(request.Purl, cancellationToken);
        return result.IsSuccess
            ? result.Value!
            : new PackageStatus(request.Purl, PackageState.Unknown, result.Error!.Message);
    }
}
