using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Advisories.Controllers;

/// <summary>The sick pen: advisories on package versions, scanning the flock, and cyber leads' risk assessments.</summary>
[ApiController]
[Route("api/v1")]
public sealed class AdvisoriesController(IAdvisoryService advisories, IAssessmentService assessments, IFixPathService fixPaths, IFlockWatch watch) : ControllerBase
{
    /// <summary>
    /// How a version gets out of the sick pen: the version or rebuild that fixes its open advisories,
    /// where that stands in the flock, the command to run, and how the projects using it are exposed.
    /// </summary>
    [HttpGet("advisories/fix-path")]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<FixPath>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> FixPath([FromQuery] string purl, CancellationToken cancellationToken) =>
        Answer(await fixPaths.GetAsync(purl, cancellationToken), Ok);

    /// <summary>The advisories affecting one version, with KEV, EPSS and any accepted risk.</summary>
    [HttpGet("advisories")]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<VersionAdvisories>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Get([FromQuery] string purl, CancellationToken cancellationToken) =>
        Answer(await advisories.ForPurlAsync(purl, cancellationToken), Ok);

    /// <summary>Checks every version in the flock now, and quarantines those with a severe advisory nobody has accepted.</summary>
    [HttpPost("advisories/scan")]
    [Authorize(Policy = FlockPolicies.Assess)]
    [ProducesResponseType<ScanResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Scan(CancellationToken cancellationToken) =>
        Answer(await advisories.ScanAsync(PersonRef.From(User), cancellationToken), Ok);

    /// <summary>How the hourly watch is doing, the same on every replica: when it last scanned the flock, what it found, and whether a feed is failing.</summary>
    [HttpGet("advisories/watch")]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<WatchStatus>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Watch(CancellationToken cancellationToken) => Ok(await watch.GetStatusAsync(cancellationToken));

    /// <summary>Risk assessments, newest first; <c>purl</c> narrows them to one package or version.</summary>
    [HttpGet("assessments")]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<IReadOnlyList<AssessmentView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Assessments([FromQuery] string? purl, CancellationToken cancellationToken) =>
        Ok(await assessments.ListAsync(purl, cancellationToken));

    /// <summary>
    /// Records a cyber lead's risk assessment: which advisories are accepted for a version, why, and
    /// for how long. A quarantined version comes back once its severe advisories are all accepted.
    /// </summary>
    [HttpPost("assessments")]
    [Authorize(Policy = FlockPolicies.Assess)]
    [ProducesResponseType<AssessmentView>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Assess([FromBody] RecordAssessment body, CancellationToken cancellationToken) =>
        Answer(await assessments.RecordAsync(body, PersonRef.From(User), cancellationToken), v => StatusCode(StatusCodes.Status201Created, v));

    private IActionResult Answer<T>(Result<T> result, Func<T, IActionResult> success)
    {
        if (result.IsSuccess)
        {
            return success(result.Value!);
        }

        var status = result.Error!.Code switch
        {
            AdvisoryErrors.Unavailable => StatusCodes.Status502BadGateway,
            AdvisoryErrors.NothingToAssess or AdvisoryErrors.MalwareCantBeAccepted or Catalogue.Contracts.CatalogueErrors.MissingHash => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };
        return Problem(statusCode: status, title: "Not done", detail: result.Error.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }
}
