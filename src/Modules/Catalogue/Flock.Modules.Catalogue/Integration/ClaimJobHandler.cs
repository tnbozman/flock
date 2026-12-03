using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Catalogue.Integration;

/// <summary>Leases a job from the catalogue schema for a module that keeps no data of its own.</summary>
internal sealed class ClaimJobHandler([FromKeyedServices(CatalogueDbContext.Schema)] IJobLease lease) : IRequestHandler<ClaimJob, bool>
{
    public Task<bool> HandleAsync(ClaimJob request, CancellationToken cancellationToken) =>
        lease.TryClaimAsync(request.Job, request.For, cancellationToken);
}
