using Flock.Modules.Agents.Contracts;
using Flock.Modules.Agents.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Agents.Controllers;

/// <summary>
/// A note to add, about a request or a package version. The idempotency key may also come as an
/// <c>Idempotency-Key</c> header. A note about one version may carry a draft risk assessment for a cyber lead.
/// </summary>
public sealed record AddNoteBody(Guid? RequestId, string? Purl, string? Text, IReadOnlyList<string>? Evidence, string? IdempotencyKey, AssessmentDraft? Draft = null);

/// <summary>
/// Notes on requests and package versions: plain text from agents and people that helps the people who decide.
/// A note never decides anything.
/// </summary>
[ApiController]
[Route("api/v1/notes")]
public sealed class NotesController(INoteService service) : ControllerBase
{
    /// <summary>
    /// Adds a note. Sent again with the same idempotency key, the note is stored once: the answer is then 200 with
    /// the note already there, rather than 201.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = FlockPolicies.Note)]
    [ProducesResponseType<NoteView>(StatusCodes.Status201Created)]
    [ProducesResponseType<NoteView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Add([FromBody] AddNoteBody body, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken cancellationToken)
    {
        var result = await service.AddAsync(
            new AddNote(body.RequestId, body.Purl, body.Text, body.Evidence, body.IdempotencyKey ?? idempotencyKey, body.Draft),
            NoteAuthor.From(User),
            cancellationToken);
        if (!result.IsSuccess)
        {
            return Failure(result.Error!);
        }

        return result.Value!.Created ? StatusCode(StatusCodes.Status201Created, result.Value.Note) : Ok(result.Value.Note);
    }

    /// <summary>The notes on a request (<c>?request=</c>) or a package version (<c>?purl=</c>), oldest first.</summary>
    [HttpGet]
    [Authorize(Policy = FlockPolicies.ReadFlock)]
    [ProducesResponseType<IReadOnlyList<NoteView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List([FromQuery] Guid? request, [FromQuery] string? purl, CancellationToken cancellationToken)
    {
        var result = await service.ListAsync(request, purl, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }

    private ObjectResult Failure(BuildingBlocks.Results.Error error) => Problem(
        statusCode: error.Code == AgentsErrors.UnknownRequest ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest,
        title: "Note not accepted",
        detail: error.Message,
        type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{error.Code}");
}
