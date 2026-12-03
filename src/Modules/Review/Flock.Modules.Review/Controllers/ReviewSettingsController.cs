using Flock.Modules.Identity.Contracts;
using Flock.Modules.Review.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Review.Controllers;

/// <summary>The review policy, on the Settings screen. Admins run it; nobody else changes it.</summary>
[ApiController]
[Authorize(Policy = FlockPolicies.Administer)]
[Route("api/v1/settings/review")]
public sealed class ReviewSettingsController(IReviewSettingsService settings) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<ReviewPolicy>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken) => Ok(await settings.GetAsync(cancellationToken));

    [HttpPut]
    [ProducesResponseType<ReviewPolicy>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Change([FromBody] ReviewPolicyChange change, CancellationToken cancellationToken) =>
        Ok(await settings.ChangeAsync(change, PersonRef.From(User), cancellationToken));
}
