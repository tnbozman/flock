using Flock.BuildingBlocks.Events;

namespace Flock.Modules.Review.Contracts;

/// <summary>A reviewer approved a request's whole tree; its new versions are now in the flock.</summary>
public sealed record TreeApproved(Guid RequestId, string Ecosystem, int ApprovedCount, string Reviewer) : IIntegrationEvent
{
    public static string EventType => "flock.review.tree-approved.v1";

    public string Subject => RequestId.ToString();

    /// <summary>True when flock's review policy approved it (a green tree), not a person.</summary>
    public bool ByPolicy { get; init; }
}

/// <summary>A reviewer turned a request's tree away, with a reason and optionally an alternative.</summary>
public sealed record TreeRejected(Guid RequestId, string Ecosystem, string Reason, string? Alternative, string Reviewer) : IIntegrationEvent
{
    public static string EventType => "flock.review.tree-rejected.v1";

    public string Subject => RequestId.ToString();
}

/// <summary>An admin changed the review policy on the Settings screen, such as turning auto-approval of green trees on or off.</summary>
/// <param name="Setting">The setting's key, such as <c>auto-approve-green</c>.</param>
/// <param name="Value">Its new value.</param>
/// <param name="ChangedBy">The admin's name.</param>
public sealed record ReviewPolicyChanged(string Setting, string Value, string ChangedBy) : IIntegrationEvent
{
    public static string EventType => "flock.review.policy-changed.v1";

    public string Subject => Setting;
}
