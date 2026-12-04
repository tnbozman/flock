using System.Text;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Assurance.Controllers;

/// <summary>
/// Release SBOMs. Its own controller because a CI workload identity holds <see cref="FlockPolicies.SbomWrite"/>
/// and nothing else, not even a look at the flock.
/// </summary>
[ApiController]
[Route("api/v1/applications")]
[Authorize(Policy = FlockPolicies.SbomWrite)]
public sealed class ReleasesController(IProductService products, IOptions<AssuranceOptions> options) : ControllerBase
{
    /// <summary>
    /// Records a release from its CycloneDX JSON SBOM (spec 1.4 to 1.6) as the body. CI sends it with its workload
    /// identity, for applications that list its repository; admins and the owning team's leads can send one by hand.
    /// flock keeps the components' package URLs, never the SBOM, and only the current and previous release per environment.
    /// </summary>
    /// <param name="key">The application.</param>
    /// <param name="version">The release; defaults to the SBOM's <c>metadata.component.version</c>.</param>
    /// <param name="environment">Where it's deployed; may be left out when the application deploys to one environment.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    [HttpPost("{key}/sboms")]
    [ProducesResponseType<ReleaseView>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> RecordRelease(string key, [FromQuery] string? version, [FromQuery] string? environment, CancellationToken cancellationToken)
    {
        var limit = options.Value.Products.MaxSbomBytes;
        if (Request.ContentLength > limit)
        {
            return TooLarge(limit);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return TooLarge(limit);
            }

            buffer.Write(chunk, 0, read);
        }

        var result = await products.RecordReleaseAsync(Sender(), key, version, environment, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), cancellationToken);
        return ApplicationsController.Answer(this, result, view => Created($"/api/v1/applications/{Uri.EscapeDataString(key)}/status", view));
    }

    private SbomSender Sender()
    {
        if (User.FindFirst(FlockClaimTypes.Repository)?.Value is { } repository)
        {
            return new SbomSender(repository, repository, null, false, false);
        }

        var person = PersonRef.From(User);
        var policies = FlockPolicies.For(User.FindAll(FlockClaimTypes.Role).Select(c => c.Value));
        return new SbomSender(person.Name, null, person, policies.Contains(FlockPolicies.Administer), policies.Contains(FlockPolicies.Review));
    }

    private ObjectResult TooLarge(int limit) =>
        Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "SBOM not recorded", detail: $"The SBOM is larger than {limit / 1024 / 1024} MB.",
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{AssuranceErrors.SbomInvalid}");

}
