namespace Flock.Modules.Notifications.Contracts;

/// <summary>
/// The kinds of notification flock sends. Stable: webhooks filter on them, and each becomes the
/// CloudEvents type <c>flock.notifications.&lt;kind&gt;.v1</c> when sent to a webhook.
/// </summary>
public static class NotificationKinds
{
    /// <summary>A version someone asked for was quarantined: a severe advisory affects it.</summary>
    public const string Quarantined = "quarantined";

    /// <summary>A version someone asked for is a lost sheep: deleted or yanked upstream, so it left the flock.</summary>
    public const string Lost = "lost";

    /// <summary>A request was approved.</summary>
    public const string RequestApproved = "request-approved";

    /// <summary>A request was rejected.</summary>
    public const string RequestRejected = "request-rejected";

    /// <summary>A request is waiting for a team lead, or a red one for a cyber lead's assessment.</summary>
    public const string RequestWaiting = "request-waiting";

    /// <summary>Upstream now publishes different bytes or hashes for an approved version: possible tampering.</summary>
    public const string UpstreamChanged = "upstream-changed";

    /// <summary>The hourly watch can't scan the flock because an advisory feed isn't answering.</summary>
    public const string WatchFailing = "watch-failing";

    /// <summary>
    /// A UTC day's governance evidence was sealed and signed, with links to it. For GRC platforms that only accept
    /// pushes: sent only to webhooks that list it, never to people.
    /// </summary>
    public const string EvidenceSealed = "evidence-sealed";

    /// <summary>A sealed day has failed checks. Cyber leads hear, and webhooks.</summary>
    public const string EvidenceFailed = "evidence-failed";

    /// <summary>
    /// A fix in what an application ships went past its patch window. The owning team and its leads hear, and
    /// webhooks (a GRC platform can open a finding from it).
    /// </summary>
    public const string FixOverdue = "fix-overdue";

    /// <summary>A release fixes a quarantined version. The people who asked for it hear, and their teams.</summary>
    public const string FixAvailable = "fix-available";

    /// <summary>An advisory below severe was found on an approved version: nothing is blocked, but its teams should know.</summary>
    public const string AdvisoryFound = "advisory-found";

    /// <summary>A cyber lead's risk acceptance runs out soon; after it, the version is quarantined again. Cyber leads hear.</summary>
    public const string RiskExpiring = "risk-expiring";

    public static readonly IReadOnlyList<string> All = [Quarantined, Lost, RequestApproved, RequestRejected, RequestWaiting, UpstreamChanged, WatchFailing, EvidenceSealed, EvidenceFailed, FixOverdue, FixAvailable, AdvisoryFound, RiskExpiring];

    /// <summary>Kinds a webhook gets only when it lists them, because they come every day.</summary>
    public static readonly IReadOnlyList<string> OptIn = [EvidenceSealed];
}
