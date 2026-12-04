using System.Text;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Insights.Contracts;
using Flock.Modules.Insights.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Insights.Controllers;

/// <summary>Insights: the health of the herd, a proposed rule replayed against history, and the audit trail.</summary>
[ApiController]
[Route("api/v1/insights")]
public sealed class InsightsController(IInsightsService service) : ControllerBase
{
    /// <summary>
    /// The dashboard for the last <paramref name="days"/> days (30 unless asked); with <paramref name="group"/>, only
    /// requests from the projects of that application or portfolio.
    /// </summary>
    [HttpGet("dashboard")]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<Dashboard>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Dashboard([FromQuery] int days = 30, [FromQuery] string? group = null, CancellationToken cancellationToken = default) =>
        Answer(await service.DashboardAsync(days, cancellationToken, group), "No dashboard");

    /// <summary>
    /// Replays a proposed auto-approval rule against the requests of the last <c>days</c> days (90 unless
    /// asked), and says what it would have done differently. Changes nothing.
    /// </summary>
    [HttpPost("replay")]
    [Authorize(Policy = FlockPolicies.Administer)]
    [ProducesResponseType<ReplayResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Replay([FromBody] ReplayRule rule, CancellationToken cancellationToken) =>
        Answer(await service.ReplayAsync(rule, cancellationToken), "Rule not replayed");

    /// <summary>The audit trail, newest first. Filter by event type (or its prefix), actor, subject and time.</summary>
    [HttpGet("audit")]
    [Authorize(Policy = FlockPolicies.Audit)]
    [ProducesResponseType<AuditPage>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Audit(
        [FromQuery] string? type, [FromQuery] string? actor, [FromQuery] string? subject, [FromQuery] DateTimeOffset? from,
        [FromQuery] long? before, [FromQuery] int limit = 100, CancellationToken cancellationToken = default) =>
        Ok(await service.AuditAsync(Filter(type, actor, subject, from, before), limit, cancellationToken));

    /// <summary>The audit trail as CSV (up to 10,000 lines), with the same filters.</summary>
    [HttpGet("audit.csv")]
    [Authorize(Policy = FlockPolicies.Audit)]
    [Produces("text/csv")]
    public async Task<IActionResult> AuditCsv(
        [FromQuery] string? type, [FromQuery] string? actor, [FromQuery] string? subject, [FromQuery] DateTimeOffset? from,
        CancellationToken cancellationToken = default) =>
        File(Encoding.UTF8.GetBytes(await service.AuditCsvAsync(Filter(type, actor, subject, from, null), cancellationToken)), "text/csv", "flock-audit.csv");

    private static AuditFilter Filter(string? type, string? actor, string? subject, DateTimeOffset? from, long? before) =>
        new(type, actor, subject, from?.ToUnixTimeMilliseconds(), before);

    private IActionResult Answer<T>(Result<T> result, string title) =>
        result.IsSuccess
            ? Ok(result.Value)
            : Problem(statusCode: result.Error!.Code == Assurance.Contracts.AssuranceErrors.GroupNotFound ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest, title: title, detail: result.Error!.Message,
                type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
}
