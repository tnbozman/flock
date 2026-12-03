using Flock.Modules.Gateway.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Gateway.Controllers;

/// <summary>The head count: every approved version looked for upstream, so lost sheep leave the flock.</summary>
[ApiController]
[Route("api/v1/head-count")]
public sealed class HeadCountController(IHeadCountService headCount) : ControllerBase
{
    /// <summary>The last head count, whichever replica ran it. 204 when there hasn't been one.</summary>
    [HttpGet]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<HeadCountResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Last(CancellationToken cancellationToken) =>
        await headCount.LastAsync(cancellationToken) is { } last ? Ok(last) : NoContent();

    /// <summary>Counts the flock now, as the nightly head count does.</summary>
    [HttpPost]
    [Authorize(Policy = FlockPolicies.CountFlock)]
    [ProducesResponseType<HeadCountResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Count(CancellationToken cancellationToken) =>
        Ok(await headCount.CountAsync(PersonRef.From(User).Name, cancellationToken));
}
