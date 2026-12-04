using Flock.BuildingBlocks.Mediator;

namespace Flock.Modules.Review.Contracts;

/// <summary>
/// The review policy in force: what decides whether a tree waits for a person. Other modules read it to
/// declare it, for example as the risk profile evidence is checked against.
/// </summary>
/// <param name="AutoApproveGreen">Green trees join the flock on flock's own policy, without a person.</param>
/// <param name="AllowSelfApproval">A team lead may approve their own request (a configuration choice, off by default).</param>
public sealed record ReviewPolicyDocument(bool AutoApproveGreen, bool AllowSelfApproval);

/// <summary>Reads the review policy in force now.</summary>
public sealed record GetReviewPolicy : IRequest<ReviewPolicyDocument>;
