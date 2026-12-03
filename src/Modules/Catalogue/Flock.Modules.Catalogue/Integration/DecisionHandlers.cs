using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Services;

namespace Flock.Modules.Catalogue.Integration;

/// <summary>Lets Intake check a whole tree against the fold.</summary>
internal sealed class GetVersionStatesHandler(IPackageStatusService service) : IRequestHandler<GetVersionStates, IReadOnlyList<VersionState>>
{
    public Task<IReadOnlyList<VersionState>> HandleAsync(GetVersionStates request, CancellationToken cancellationToken) =>
        service.GetStatesAsync(request.Packages, cancellationToken);
}

/// <summary>Lets Review record a reviewer's decision in the fold.</summary>
internal sealed class RecordDecisionHandler(IDecisionService service) : IRequestHandler<RecordDecision, Result<int>>
{
    public Task<Result<int>> HandleAsync(RecordDecision request, CancellationToken cancellationToken) =>
        service.RecordAsync(request, cancellationToken);
}
