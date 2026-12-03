using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Catalogue.Controllers;

/// <summary>Package status for developers, the UI and CI.</summary>
[ApiController]
[Authorize(Policy = FlockPolicies.ReadFlock)]
[Route("api/v1/status")]
public sealed class StatusController(IPackageStatusService service) : ControllerBase
{
    /// <summary>Returns where a package version stands, for example <c>?purl=pkg:npm/left-pad@1.3.0</c>.</summary>
    [HttpGet]
    [ProducesResponseType<PackageStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Get([FromQuery] string? purl, CancellationToken cancellationToken)
    {
        var result = await service.GetStatusAsync(purl ?? string.Empty, cancellationToken);
        if (result.IsSuccess)
        {
            return Ok(result.Value);
        }

        return Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Invalid package URL",
            detail: result.Error!.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }
}
