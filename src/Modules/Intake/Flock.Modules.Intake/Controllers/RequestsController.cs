using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Intake.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Intake.Controllers;

/// <summary>Asking for packages: upload a lockfile, and flock works out what needs a decision.</summary>
[ApiController]
[Route("api/v1/requests")]
public sealed class RequestsController(IRequestService service) : ControllerBase
{
    /// <summary>
    /// Asks for a lockfile's whole tree to join the flock. Versions already in it need nothing;
    /// the rest wait for a reviewer. Upstream is checked for every new version's hash.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = FlockPolicies.Request)]
    [RequestSizeLimit(16 * 1024 * 1024)]
    [ProducesResponseType<RequestDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Submit([FromBody] SubmitRequest request, CancellationToken cancellationToken)
    {
        var result = await service.SubmitAsync(request, PersonRef.From(User), cancellationToken);
        if (result.IsSuccess)
        {
            return CreatedAtAction(nameof(Get), new { id = result.Value!.Summary.Id }, result.Value);
        }

        var status = result.Error!.Code == IntakeErrors.UpstreamUnavailable ? StatusCodes.Status502BadGateway : StatusCodes.Status400BadRequest;
        return Problem(statusCode: status, title: "Request not accepted", detail: result.Error.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }

    /// <summary>Requests, newest first. <c>mine=true</c> shows only the caller's own.</summary>
    [HttpGet]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<IReadOnlyList<RequestSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] RequestStatus? status, [FromQuery] bool mine, CancellationToken cancellationToken) =>
        Ok(await service.ListAsync(status, mine ? PersonRef.From(User).Id : null, cancellationToken));

    /// <summary>One request with its whole tree.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<RequestDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        await service.GetAsync(id, cancellationToken) is { } detail
            ? Ok(detail)
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "No such request",
                type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{IntakeErrors.NotFound}");
}
