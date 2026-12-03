using Flock.Modules.Identity.Contracts;
using Flock.Modules.Notifications.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Notifications.Controllers;

/// <summary>Which ones to mark read: these ids, or every one when <c>All</c> is true.</summary>
public sealed record MarkRead(IReadOnlyList<Guid>? Ids, bool All = false);

/// <summary>A person's notifications: their own, and those for the roles they hold.</summary>
[ApiController]
[Route("api/v1/notifications")]
[Authorize(Policy = FlockPolicies.ReadFlock)]
public sealed class NotificationsController(INotificationService notifications) : ControllerBase
{
    /// <summary>The newest notifications for the signed-in person, and how many are unread.</summary>
    [HttpGet]
    [ProducesResponseType<Inbox>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken) =>
        Ok(await notifications.InboxAsync(PersonRef.From(User), Roles(), cancellationToken));

    /// <summary>Marks notifications read.</summary>
    [HttpPost("read")]
    [ProducesResponseType<int>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Read([FromBody] MarkRead body, CancellationToken cancellationToken)
    {
        if (!body.All && (body.Ids is null || body.Ids.Count is 0 or > 500))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Nothing to mark", detail: "Send up to 500 ids, or all: true.",
                type: "https://github.com/tnbozman/flock/blob/main/docs/errors.md#notifications.invalid-request");
        }

        return Ok(await notifications.MarkReadAsync(PersonRef.From(User), Roles(), body.All ? null : body.Ids, cancellationToken));
    }

    private string[] Roles() => [.. User.FindAll(FlockClaimTypes.Role).Select(c => c.Value).Distinct(StringComparer.Ordinal)];
}
