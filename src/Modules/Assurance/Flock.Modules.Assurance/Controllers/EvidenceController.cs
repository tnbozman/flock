using System.Text;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Assurance.Controllers;

/// <summary>The public key days are signed with.</summary>
public sealed record EvidenceKey(string KeyId, string Algorithm, string PublicKeyPem, bool Ephemeral);

/// <summary>
/// Governance evidence for GRC collectors (version 1, <c>docs/evidence.md</c>): each UTC day's checks, sealed,
/// signed and chained to the day before. Read-only. Collectors hold the <c>flock.evidence-collector</c> role.
/// </summary>
[ApiController]
[Route("api/v1/evidence")]
[Authorize(Policy = FlockPolicies.Evidence)]
public sealed class EvidenceController(IEvidenceService evidence, IRiskProfileService profiles, IEvidenceSigner signer, IProductService products, IEvidenceReportService reports) : ControllerBase
{
    /// <summary>Whether days can be sealed (a signing key is configured), and the latest sealed day.</summary>
    [HttpGet]
    [ProducesResponseType<EvidenceStatus>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken cancellationToken) => Ok(await evidence.StatusAsync(cancellationToken));

    /// <summary>
    /// Sealed days between <c>from</c> and <c>to</c> (the last 90 days unless asked), newest first, with whether any
    /// outcome changed from the day before: fetch the signed file when it did, and once a month.
    /// </summary>
    [HttpGet("days")]
    [ProducesResponseType<IReadOnlyList<SealedDaySummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Days([FromQuery] string? from, [FromQuery] string? to, CancellationToken cancellationToken) =>
        Answer(await evidence.DaysAsync(from, to, cancellationToken), Ok);

    /// <summary>The signed day: an in-toto statement in a DSSE envelope. Never changes once sealed.</summary>
    [HttpGet("days/{date}")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Day(string date, CancellationToken cancellationToken) =>
        Answer(await evidence.EnvelopeAsync(date, cancellationToken), envelope => Content(envelope, "application/json", Encoding.UTF8));

    /// <summary>
    /// A day's checks (schema <c>flock.evidence.checks/v1</c>): the signed predicate for a sealed day, or computed
    /// now, unsigned, for today, an unsealed day, or a scope (<c>group</c> or <c>project</c>).
    /// </summary>
    [HttpGet("days/{date}/checks")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Checks(string date, [FromQuery] string? group, [FromQuery] string? project, CancellationToken cancellationToken) =>
        Answer(await evidence.ChecksAsync(date, group, project, cancellationToken), checks => Content(checks.ToJsonString(), "application/json", Encoding.UTF8));

    /// <summary>
    /// The committee and board report (schema <c>flock.evidence.report/v1</c>) for a period (the last 30 finished days
    /// unless asked): each check's record, whether every day was sealed, and one line per product. For the whole flock,
    /// or a portfolio or application (<c>group</c>, up to 92 days). Computed when asked, unsigned.
    /// </summary>
    [HttpGet("report")]
    [ProducesResponseType<EvidenceReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Report([FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? group, CancellationToken cancellationToken) =>
        Answer(await reports.BuildAsync(from, to, group, cancellationToken), Ok);

    /// <summary>
    /// An application's patching and supply-chain status (schema <c>flock.evidence.application/v1</c>): its five
    /// checks, releases and known vulnerabilities. Computed when asked, unsigned.
    /// </summary>
    [HttpGet("applications/{key}/status")]
    [ProducesResponseType<ApplicationStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ApplicationStatus(string key, CancellationToken cancellationToken) =>
        ApplicationsController.Answer(this, await products.StatusAsync(key, cancellationToken), Ok);

    /// <summary>A CycloneDX 1.6 VEX document for one of the application's releases.</summary>
    [HttpGet("applications/{key}/releases/{version}/vex")]
    [Produces("application/vnd.cyclonedx+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Vex(string key, string version, [FromQuery] string? environment, CancellationToken cancellationToken) =>
        ApplicationsController.Answer(this, await products.VexAsync(key, version, environment, cancellationToken),
            vex => Content(vex.ToJsonString(), "application/vnd.cyclonedx+json", Encoding.UTF8));

    /// <summary>The review policy in force, the approved risk profile, and whether they match.</summary>
    [HttpGet("risk-profile")]
    [ProducesResponseType<RiskProfileView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RiskProfile(CancellationToken cancellationToken) => Ok(await profiles.GetAsync(cancellationToken));

    /// <summary>Approves the review policy in force as the risk profile. Cyber leads only.</summary>
    [HttpPost("risk-profile")]
    [Authorize(Policy = FlockPolicies.Assess)]
    [ProducesResponseType<RiskProfileView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ApproveRiskProfile(CancellationToken cancellationToken) =>
        Ok(await profiles.ApproveAsync(PersonRef.From(User), cancellationToken));

    /// <summary>The public key sealed days are signed with, for verifying them offline. Public: a key proves nothing on its own.</summary>
    [HttpGet("keys")]
    [AllowAnonymous]
    [ProducesResponseType<IReadOnlyList<EvidenceKey>>(StatusCodes.Status200OK)]
    public IActionResult Keys() =>
        Ok(signer.IsConfigured ? new[] { new EvidenceKey(signer.KeyId!, "ecdsa-p256-sha256", signer.PublicKeyPem!, signer.IsEphemeral) } : []);

    /// <summary>The JSON Schema of the checks document. Public, so collectors can validate against it.</summary>
    [HttpGet("schemas/checks-v1.json")]
    [AllowAnonymous]
    [Produces("application/schema+json")]
    public IActionResult ChecksSchema() => Schema("evidence-checks-v1.schema.json");

    /// <summary>The JSON Schema of an application's status document. Public, like the checks schema.</summary>
    [HttpGet("schemas/application-v1.json")]
    [AllowAnonymous]
    [Produces("application/schema+json")]
    public IActionResult ApplicationSchema() => Schema("evidence-application-v1.schema.json");

    /// <summary>
    /// The check catalogue (<c>flock.evidence.catalogue/v1</c>): every check, what it proves and what it leaves for a
    /// person, for mapping to any GRC framework as partial coverage. Public: it describes flock, not its data.
    /// </summary>
    [HttpGet("catalogue")]
    [AllowAnonymous]
    [Produces("application/json")]
    public IActionResult Catalogue() => Content(CheckCatalogue.Json, "application/json", Encoding.UTF8);

    /// <summary>The JSON Schema of the report. Public, like the other schemas.</summary>
    [HttpGet("schemas/report-v1.json")]
    [AllowAnonymous]
    [Produces("application/schema+json")]
    public IActionResult ReportSchema() => Schema("evidence-report-v1.schema.json");

    private ContentResult Schema(string name)
    {
        using var stream = typeof(EvidenceController).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return Content(reader.ReadToEnd(), "application/schema+json", Encoding.UTF8);
    }

    private IActionResult Answer<T>(Result<T> result, Func<T, IActionResult> ok)
    {
        if (result.IsSuccess)
        {
            return ok(result.Value!);
        }

        var status = result.Error!.Code is AssuranceErrors.DayNotSealed or AssuranceErrors.GroupNotFound ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest;
        return Problem(statusCode: status, title: "No evidence", detail: result.Error.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }
}
