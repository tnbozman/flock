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

/// <summary>Lets the Advisories module see the whole flock, to scan it.</summary>
internal sealed class ListApprovedPackagesHandler(IQuarantineService service) : IRequestHandler<ListApprovedPackages, IReadOnlyList<PackageKey>>
{
    public Task<IReadOnlyList<PackageKey>> HandleAsync(ListApprovedPackages request, CancellationToken cancellationToken) =>
        service.ListApprovedAsync(request.Ecosystem, cancellationToken);
}

/// <summary>Lets the Advisories module's watch look for fixes to quarantined versions.</summary>
internal sealed class ListQuarantinedPackagesHandler(IQuarantineService service) : IRequestHandler<ListQuarantinedPackages, IReadOnlyList<PackageKey>>
{
    public Task<IReadOnlyList<PackageKey>> HandleAsync(ListQuarantinedPackages request, CancellationToken cancellationToken) =>
        service.ListQuarantinedAsync(cancellationToken);
}

/// <summary>Lets the Advisories module quarantine versions at once.</summary>
internal sealed class QuarantineVersionsHandler(IQuarantineService service) : IRequestHandler<QuarantineVersions, int>
{
    public Task<int> HandleAsync(QuarantineVersions request, CancellationToken cancellationToken) =>
        service.QuarantineAsync(request, cancellationToken);
}

/// <summary>Lets the Advisories module record a cyber lead's risk acceptance in the fold.</summary>
internal sealed class AcceptRiskHandler(IQuarantineService service) : IRequestHandler<AcceptRisk, Result<PackageState>>
{
    public Task<Result<PackageState>> HandleAsync(AcceptRisk request, CancellationToken cancellationToken) =>
        service.AcceptRiskAsync(request, cancellationToken);
}

/// <summary>Lets the Gateway's head count record which versions upstream deprecates.</summary>
internal sealed class RecordDeprecationsHandler(IQuarantineService service) : IRequestHandler<RecordDeprecations, int>
{
    public Task<int> HandleAsync(RecordDeprecations request, CancellationToken cancellationToken) =>
        service.RecordDeprecationsAsync(request, cancellationToken);
}
