using Flock.BuildingBlocks.Results;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Review.Controllers;

/// <summary>An approval, with an optional note.</summary>
public sealed record ApproveBody(string? Reason);

/// <summary>A rejection: why, and optionally what to use instead (a package URL with a version).</summary>
public sealed record RejectBody(string? Reason, string? Alternative);

/// <summary>
/// Who joins the flock. Reviewers decide here, under their SSO role; the decision covers a
/// request's whole tree. Agents never approve.
/// </summary>
[ApiController]
[Authorize(Policy = FlockPolicies.Review)]
[Route("api/v1/review")]
public sealed class ReviewController(IReviewService service) : ControllerBase
{
    /// <summary>Requests waiting for a decision, oldest first; trees that can't be approved last.</summary>
    [HttpGet("queue")]
    [ProducesResponseType<IReadOnlyList<RequestSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Queue(CancellationToken cancellationToken) => Ok(await service.QueueAsync(cancellationToken));

    /// <summary>Approves the request's whole tree at the hashes upstream serves.</summary>
    [HttpPost("{id:guid}/approve")]
    [ProducesResponseType<RequestDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Approve(Guid id, [FromBody] ApproveBody? body, CancellationToken cancellationToken) =>
        Answer(await service.ApproveAsync(id, body?.Reason, PersonRef.From(User), cancellationToken));

    /// <summary>Rejects the request's tree with a reason, and optionally an alternative.</summary>
    [HttpPost("{id:guid}/reject")]
    [ProducesResponseType<RequestDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectBody body, CancellationToken cancellationToken) =>
        Answer(await service.RejectAsync(id, body.Reason, body.Alternative, PersonRef.From(User), cancellationToken));

    private IActionResult Answer(Result<RequestDetail> result)
    {
        if (result.IsSuccess)
        {
            return Ok(result.Value);
        }

        var status = result.Error!.Code switch
        {
            ReviewErrors.NotFound => StatusCodes.Status404NotFound,
            ReviewErrors.OwnRequest or ReviewErrors.NotYourTeam => StatusCodes.Status403Forbidden,
            ReviewErrors.ReasonRequired or ReviewErrors.InvalidAlternative => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        };
        return Problem(statusCode: status, title: "Decision not recorded", detail: result.Error.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }
}
