using System.Globalization;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Review.Contracts;
using Flock.Modules.Review.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Review.Services;

/// <summary>The review policy in force, and who last changed it in flock (null while it is the configured default).</summary>
public sealed record ReviewPolicy(bool AutoApproveGreen, bool AllowSelfApproval, string? UpdatedBy, DateTimeOffset? UpdatedAt);

/// <summary>What an admin may change about review. Only what is sent changes.</summary>
public sealed record ReviewPolicyChange(bool? AutoApproveGreen);

/// <summary>
/// The review policy: the configured defaults (<c>Review</c> settings), overridden by what an admin
/// changed on the Settings screen. Self-approval stays a configuration choice, never a click.
/// </summary>
public interface IReviewSettingsService
{
    Task<ReviewPolicy> GetAsync(CancellationToken cancellationToken);

    Task<ReviewPolicy> ChangeAsync(ReviewPolicyChange change, PersonRef admin, CancellationToken cancellationToken);
}

internal sealed partial class ReviewSettingsService(
    IReviewSettingsRepository settings,
    IOptions<ReviewOptions> options,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<ReviewSettingsService> logger) : IReviewSettingsService
{
    public const string AutoApproveGreenKey = "auto-approve-green";

    public async Task<ReviewPolicy> GetAsync(CancellationToken cancellationToken)
    {
        var stored = await settings.FindAsync(AutoApproveGreenKey, cancellationToken);
        var autoApprove = stored is not null && bool.TryParse(stored.Value, out var value) ? value : options.Value.AutoApproveGreen;
        return new ReviewPolicy(autoApprove, options.Value.AllowSelfApproval, stored?.UpdatedByName, stored?.UpdatedAt);
    }

    public async Task<ReviewPolicy> ChangeAsync(ReviewPolicyChange change, PersonRef admin, CancellationToken cancellationToken)
    {
        if (change.AutoApproveGreen is { } autoApprove)
        {
            await settings.SetAsync(new ReviewSettingRecord
            {
                Key = AutoApproveGreenKey,
                Value = autoApprove.ToString(CultureInfo.InvariantCulture).ToLowerInvariant(),
                UpdatedById = admin.Id,
                UpdatedByName = admin.Name,
                UpdatedAt = clock.GetUtcNow(),
            }, cancellationToken);
            LogChanged(logger, AutoApproveGreenKey, autoApprove, admin.Id);
            await events.PublishAsync(ReviewService.EventSource,
                new ReviewPolicyChanged(AutoApproveGreenKey, autoApprove ? "true" : "false", admin.Name), cancellationToken);
        }

        return await GetAsync(cancellationToken);
    }

    [LoggerMessage(EventId = 6011, Level = LogLevel.Warning, Message = "Review setting {Key} set to {Value} by {AdminId}")]
    private static partial void LogChanged(ILogger logger, string key, bool value, string adminId);
}
