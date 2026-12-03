using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Catalogue.Controllers;

/// <summary>The fold: every version flock knows of, and who decided what.</summary>
[ApiController]
[Authorize(Policy = FlockPolicies.ReadFlock)]
[Route("api/v1/packages")]
public sealed class PackagesController(IPackagesService service) : ControllerBase
{
    /// <summary>Versions matching a name search, optionally in one state, up to 500.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<PackageVersionView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search([FromQuery] string? ecosystem, [FromQuery] string? q, [FromQuery] PackageState? state, CancellationToken cancellationToken) =>
        Ok(await service.SearchAsync(ecosystem, q, state, cancellationToken));

    /// <summary>A package's audit log, newest first: every state change, who made it and why.</summary>
    [HttpGet("history")]
    [ProducesResponseType<IReadOnlyList<HistoryEntry>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History([FromQuery] string ecosystem, [FromQuery] string name, CancellationToken cancellationToken) =>
        Ok(await service.HistoryAsync(ecosystem, name, cancellationToken));
}
