using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Review.Contracts;
using Flock.Modules.Review.Services;

namespace Flock.Modules.Review.Integration;

/// <summary>Answers <see cref="GetReviewPolicy"/> for other modules.</summary>
internal sealed class GetReviewPolicyHandler(IReviewSettingsService settings) : IRequestHandler<GetReviewPolicy, ReviewPolicyDocument>
{
    public async Task<ReviewPolicyDocument> HandleAsync(GetReviewPolicy request, CancellationToken cancellationToken)
    {
        var policy = await settings.GetAsync(cancellationToken);
        return new ReviewPolicyDocument(policy.AutoApproveGreen, policy.AllowSelfApproval);
    }
}
