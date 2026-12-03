using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Services;

namespace Flock.Modules.Advisories.Integration;

/// <summary>Lets Intake check a requested tree for advisories, through the mediator.</summary>
internal sealed class FindAdvisoriesHandler(IAdvisoryService service) : IRequestHandler<FindAdvisories, Result<IReadOnlyList<VersionAdvisories>>>
{
    public Task<Result<IReadOnlyList<VersionAdvisories>>> HandleAsync(FindAdvisories request, CancellationToken cancellationToken) =>
        service.FindAsync(request.Ecosystem, request.Versions, cancellationToken);
}
