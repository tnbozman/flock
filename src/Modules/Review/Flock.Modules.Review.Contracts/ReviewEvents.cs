using Flock.BuildingBlocks.Events;

namespace Flock.Modules.Review.Contracts;

/// <summary>A reviewer approved a request's whole tree; its new versions are now in the flock.</summary>
public sealed record TreeApproved(Guid RequestId, string Ecosystem, int ApprovedCount, string Reviewer) : IIntegrationEvent
{
    public static string EventType => "flock.review.tree-approved.v1";

    public string Subject => RequestId.ToString();
}

/// <summary>A reviewer turned a request's tree away, with a reason and optionally an alternative.</summary>
public sealed record TreeRejected(Guid RequestId, string Ecosystem, string Reason, string? Alternative, string Reviewer) : IIntegrationEvent
{
    public static string EventType => "flock.review.tree-rejected.v1";

    public string Subject => RequestId.ToString();
}
