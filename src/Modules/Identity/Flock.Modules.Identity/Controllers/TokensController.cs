using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Identity.Controllers;

/// <summary>
/// What to call a new token, and how many days it lasts (1 to 90). <c>Agent</c> makes an agent token, for an
/// assistant or the flock agent: it always reads, and <c>Scopes</c> may add <c>request</c> and <c>note</c>.
/// </summary>
public sealed record CreateTokenBody(string? Name, int Days = 30, bool Agent = false, IReadOnlyList<string>? Scopes = null);

/// <summary>
/// Personal access tokens for package managers on laptops. Creating one needs a flock role and a
/// real sign-in; the token itself only ever reads.
/// </summary>
[ApiController]
[Authorize(Policy = FlockPolicies.ReadFlock)]
[Route("api/v1/tokens")]
public sealed class TokensController(IAccessTokenService service) : ControllerBase
{
    /// <summary>The caller's tokens, newest first, without the token values.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<AccessTokenView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken) =>
        Ok(await service.ListAsync(SignedInPerson.From(User), cancellationToken));

    /// <summary>Creates a token. The response is the only time its value is shown.</summary>
    [HttpPost]
    [ProducesResponseType<CreatedAccessToken>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Create([FromBody] CreateTokenBody body, CancellationToken cancellationToken)
    {
        var result = await service.CreateAsync(SignedInPerson.From(User), body.Name, body.Days, cancellationToken, body.Agent ? body.Scopes ?? [] : null);
        if (result.IsSuccess)
        {
            Response.Headers.CacheControl = "no-store";
            return StatusCode(StatusCodes.Status201Created, result.Value);
        }

        return Problem(
            statusCode: result.Error!.Code is AccessTokenErrors.FromToken or AccessTokenErrors.ScopeNotHeld ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest,
            title: "Token not created",
            detail: result.Error.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }

    /// <summary>Revokes one of the caller's tokens.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken cancellationToken) =>
        await service.RevokeAsync(SignedInPerson.From(User), id, cancellationToken)
            ? NoContent()
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "No such token");
}
