namespace Flock.Modules.Insights.Contracts;

/// <summary>Stable error codes Insights returns. Documented in <c>docs/errors.md</c>.</summary>
public static class InsightsErrors
{
    /// <summary>A window of days outside 1 to 365.</summary>
    public const string InvalidWindow = "insights.invalid-window";

    /// <summary>A proposed rule that auto-approves nothing, or names an unknown tier or ecosystem.</summary>
    public const string InvalidRule = "insights.invalid-rule";
}

/// <summary>What to look for in the audit trail. Every part is optional.</summary>
/// <param name="Type">An event type, such as <c>flock.review.tree-approved.v1</c>, or its prefix, such as <c>flock.review.</c>.</param>
/// <param name="Actor">Part of who caused it.</param>
/// <param name="Subject">The subject exactly: a request id or a package URL.</param>
/// <param name="FromMs">From this time, in Unix milliseconds.</param>
/// <param name="BeforeMs">Before this time, in Unix milliseconds (the cursor for the next page).</param>
public sealed record AuditFilter(string? Type, string? Actor, string? Subject, long? FromMs, long? BeforeMs);
