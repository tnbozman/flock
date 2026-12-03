using Flock.BuildingBlocks.Events;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Services;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Review.Integration;

/// <summary>
/// Approves green trees as they arrive, and trees that turn green once a cyber lead's assessment
/// clears them. A failure here never fails the request: the tree simply waits for a team lead.
/// </summary>
internal sealed partial class AutoApproval(IReviewService service, ILogger<AutoApproval> logger)
    : IIntegrationEventHandler<RequestSubmitted>, IIntegrationEventHandler<RequestReassessed>
{
    public Task HandleAsync(CloudEvent<RequestSubmitted> envelope, CancellationToken cancellationToken) =>
        envelope.Data is { Tier: Tier.Green, BlockedCount: 0 } ? ApproveAsync(envelope.Data.RequestId, cancellationToken) : Task.CompletedTask;

    public Task HandleAsync(CloudEvent<RequestReassessed> envelope, CancellationToken cancellationToken) =>
        envelope.Data is { Tier: Tier.Green, BlockedCount: 0, NeedsAssessmentCount: 0 } ? ApproveAsync(envelope.Data.RequestId, cancellationToken) : Task.CompletedTask;

    private async Task ApproveAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var result = await service.ApproveByPolicyAsync(requestId, cancellationToken);
        if (!result.IsSuccess)
        {
            LogLeftForReview(logger, requestId, result.Error!.Code, result.Error.Message);
        }
    }

    [LoggerMessage(EventId = 6005, Level = LogLevel.Information, Message = "Request {RequestId} left for a team lead ({Code}): {Reason}")]
    private static partial void LogLeftForReview(ILogger logger, Guid requestId, string code, string reason);
}
