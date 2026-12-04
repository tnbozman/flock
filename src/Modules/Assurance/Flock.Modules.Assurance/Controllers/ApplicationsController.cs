using System.Text;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Assurance.Controllers;

/// <summary>
/// Applications as products: everyone with a role sees where an application stands against the patch windows of
/// the risk profile. GRC collectors read the same under <c>/api/v1/evidence</c>; CI records releases through
/// <see cref="ReleasesController"/>.
/// </summary>
[ApiController]
[Route("api/v1/applications")]
[Authorize(Policy = FlockPolicies.ReadFlock)]
public sealed class ApplicationsController(IProductService products) : ControllerBase
{
    /// <summary>The application's five checks, its releases, and every known vulnerability in what it ships (schema <c>flock.evidence.application/v1</c>).</summary>
    [HttpGet("{key}/status")]
    [ProducesResponseType<ApplicationStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Status(string key, CancellationToken cancellationToken) =>
        Answer(await products.StatusAsync(key, cancellationToken), Ok);

    /// <summary>A CycloneDX 1.6 VEX document for a release.</summary>
    [HttpGet("{key}/releases/{version}/vex")]
    [Produces("application/vnd.cyclonedx+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Vex(string key, string version, [FromQuery] string? environment, CancellationToken cancellationToken) =>
        Answer(await products.VexAsync(key, version, environment, cancellationToken), vex => Content(vex.ToJsonString(), "application/vnd.cyclonedx+json", Encoding.UTF8));

    internal static IActionResult Answer<T>(ControllerBase controller, Result<T> result, Func<T, IActionResult> ok)
    {
        if (result.IsSuccess)
        {
            return ok(result.Value!);
        }

        var status = result.Error!.Code switch
        {
            AssuranceErrors.GroupNotFound or AssuranceErrors.ReleaseNotFound => StatusCodes.Status404NotFound,
            AssuranceErrors.SbomForbidden => StatusCodes.Status403Forbidden,
            AssuranceErrors.AdvisoriesUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
        return controller.Problem(statusCode: status, title: "Application", detail: result.Error.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }

    private IActionResult Answer<T>(Result<T> result, Func<T, IActionResult> ok) => Answer(this, result, ok);
}
