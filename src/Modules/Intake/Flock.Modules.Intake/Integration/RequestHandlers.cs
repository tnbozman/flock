using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Intake.Services;

namespace Flock.Modules.Intake.Integration;

internal sealed class GetRequestHandler(IRequestService service) : IRequestHandler<GetRequest, RequestDetail?>
{
    public Task<RequestDetail?> HandleAsync(GetRequest request, CancellationToken cancellationToken) =>
        service.GetAsync(request.Id, cancellationToken);
}

internal sealed class ListRequestsHandler(IRequestService service) : IRequestHandler<ListRequests, IReadOnlyList<RequestSummary>>
{
    public Task<IReadOnlyList<RequestSummary>> HandleAsync(ListRequests request, CancellationToken cancellationToken) =>
        service.ListAsync(request.Status, null, cancellationToken);
}

internal sealed class FindPendingRequestHandler(IRequestService service) : IRequestHandler<FindPendingRequest, Guid?>
{
    public Task<Guid?> HandleAsync(FindPendingRequest request, CancellationToken cancellationToken) =>
        service.FindPendingAsync(request, cancellationToken);
}

internal sealed class CloseRequestHandler(IRequestService service) : IRequestHandler<CloseRequest, Result<RequestDetail>>
{
    public Task<Result<RequestDetail>> HandleAsync(CloseRequest request, CancellationToken cancellationToken) =>
        service.CloseAsync(request, cancellationToken);
}

internal sealed class ReopenRequestHandler(IRequestService service) : IRequestHandler<ReopenRequest, bool>
{
    public Task<bool> HandleAsync(ReopenRequest request, CancellationToken cancellationToken) =>
        service.ReopenAsync(request.Id, cancellationToken);
}

/// <summary>A cyber lead accepted a version's risk: pending requests holding it are checked again.</summary>
internal sealed class ReassessOnRiskAccepted(IRequestService service) : IIntegrationEventHandler<RiskAccepted>
{
    public Task HandleAsync(CloudEvent<RiskAccepted> envelope, CancellationToken cancellationToken) =>
        service.ReassessAsync(envelope.Data, cancellationToken);
}

internal sealed class FindRequestersHandler(IRequestService service) : IRequestHandler<FindRequesters, IReadOnlyList<Requester>>
{
    public Task<IReadOnlyList<Requester>> HandleAsync(FindRequesters request, CancellationToken cancellationToken) =>
        service.FindRequestersAsync(request, cancellationToken);
}

internal sealed class FindUsageHandler(IRequestService service) : IRequestHandler<FindUsage, IReadOnlyList<PackageUsage>>
{
    public Task<IReadOnlyList<PackageUsage>> HandleAsync(FindUsage request, CancellationToken cancellationToken) =>
        service.FindUsageAsync(request, cancellationToken);
}

internal sealed class ListProjectPackagesHandler(IRequestService service) : IRequestHandler<ListProjectPackages, IReadOnlyList<ProjectPackage>>
{
    public Task<IReadOnlyList<ProjectPackage>> HandleAsync(ListProjectPackages request, CancellationToken cancellationToken) =>
        service.ListProjectPackagesAsync(request, cancellationToken);
}

/// <summary>Lets the MCP server ask for packages on the same path as <c>POST /api/v1/requests</c>.</summary>
internal sealed class SubmitPackageRequestHandler(IRequestService service) : IRequestHandler<SubmitPackageRequest, Result<RequestDetail>>
{
    public Task<Result<RequestDetail>> HandleAsync(SubmitPackageRequest request, CancellationToken cancellationToken) =>
        service.SubmitAsync(
            new SubmitRequest(request.Ecosystem, request.Project, request.Justification, request.Lockfile, request.TeamId),
            new PersonRef(request.RequesterId, request.RequesterName),
            cancellationToken);
}
