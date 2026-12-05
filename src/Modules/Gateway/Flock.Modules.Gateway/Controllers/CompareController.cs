using Flock.BuildingBlocks.Packages;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Gateway.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Gateway.Controllers;

/// <summary>What changed inside a package between two versions, for the people (and agents) reviewing it.</summary>
[ApiController]
[Route("api/v1/compare")]
public sealed class CompareController(IComparisonService comparisons) : ControllerBase
{
    /// <summary>
    /// Compares <c>purl</c> with an earlier version of the same package (<c>from</c>, or the release upstream lists
    /// before it): files added, removed and changed, and what the newer one does that the older one didn't. The
    /// archives are read in memory, verified and dropped; the answer never holds file contents.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<VersionComparison>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Compare([FromQuery] string purl, [FromQuery] string? from, CancellationToken cancellationToken)
    {
        if (!PackageUrl.TryParse(purl, out var parsed) || parsed.Version is null)
        {
            return Problem(StatusCodes.Status400BadRequest, GatewayErrors.NotComparable, "The purl must look like pkg:<type>/<name>@<version>.");
        }

        var result = await comparisons.CompareAsync(new CompareVersions(parsed.Type, parsed.FullName, parsed.Version, string.IsNullOrWhiteSpace(from) ? null : from), cancellationToken);
        if (result.IsSuccess)
        {
            return Ok(result.Value);
        }

        var status = result.Error!.Code switch
        {
            GatewayErrors.UpstreamUnavailable => StatusCodes.Status502BadGateway,
            GatewayErrors.ArchiveMismatch => StatusCodes.Status409Conflict,
            GatewayErrors.ArchiveTooLarge or GatewayErrors.InvalidArchive => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status400BadRequest,
        };
        return Problem(status, result.Error.Code, result.Error.Message);
    }

    private ObjectResult Problem(int status, string code, string detail) =>
        Problem(statusCode: status, title: "Not compared", detail: detail, type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{code}");
}
