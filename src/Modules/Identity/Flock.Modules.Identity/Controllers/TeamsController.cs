using Flock.BuildingBlocks.Results;
using Flock.Modules.Identity.Authentication;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace Flock.Modules.Identity.Controllers;

/// <summary>Teams, provisioned from the identity provider, and the tokens a team owns for its CI.</summary>
[ApiController]
[Authorize(Policy = FlockPolicies.ReadFlock)]
[Route("api/v1/teams")]
public sealed class TeamsController(ITeamService teams) : ControllerBase
{
    /// <summary>Every team, with how many people it has.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<TeamSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken) => Ok(await teams.ListAsync(cancellationToken));

    /// <summary>A team and its people.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<TeamDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        Answer(await teams.GetAsync(SignedInPerson.From(User), id, cancellationToken), Ok);

    /// <summary>The team's tokens. For its own people and admins.</summary>
    [HttpGet("{id:guid}/tokens")]
    [ProducesResponseType<IReadOnlyList<AccessTokenView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Tokens(Guid id, CancellationToken cancellationToken) =>
        Answer(await teams.ListTokensAsync(SignedInPerson.From(User), id, cancellationToken), Ok);

    /// <summary>Creates a team token, such as one for CI. The response is the only time its value is shown.</summary>
    [HttpPost("{id:guid}/tokens")]
    [ProducesResponseType<CreatedAccessToken>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateToken(Guid id, [FromBody] CreateTokenBody body, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Answer(await teams.CreateTokenAsync(SignedInPerson.From(User), id, body.Name, body.Days, cancellationToken, body.Agent ? body.Scopes ?? [] : null), v => StatusCode(StatusCodes.Status201Created, v));
    }

    /// <summary>Revokes one of the team's tokens.</summary>
    [HttpDelete("{id:guid}/tokens/{tokenId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeToken(Guid id, Guid tokenId, CancellationToken cancellationToken) =>
        Answer(await teams.RevokeTokenAsync(SignedInPerson.From(User), id, tokenId, cancellationToken),
            revoked => revoked ? NoContent() : Problem(statusCode: StatusCodes.Status404NotFound, title: "No such token"));

    private IActionResult Answer<T>(Result<T> result, Func<T, IActionResult> ok) =>
        result.IsSuccess
            ? ok(result.Value!)
            : Problem(
                statusCode: result.Error!.Code switch
                {
                    TeamErrors.NotFound => StatusCodes.Status404NotFound,
                    TeamErrors.NotMember or AccessTokenErrors.FromToken or AccessTokenErrors.ScopeNotHeld or AccessTokenErrors.NotTeamLead => StatusCodes.Status403Forbidden,
                    _ => StatusCodes.Status400BadRequest,
                },
                title: "Not done",
                detail: result.Error.Message,
                type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
}

/// <summary>What to call a provisioning token, and how many days it lasts (1 to 730).</summary>
public sealed record CreateProvisioningTokenBody(string? Name, int Days = 365);

/// <summary>
/// Provisioning: how SCIM is set up (admins), and the tokens SCIM clients use (super admins only:
/// they're keys, kept under Keys and vaults).
/// </summary>
[ApiController]
[Route("api/v1/provisioning")]
public sealed class ProvisioningController(
    IProvisioningTokenService tokens,
    IdentityProviderRegistry registry,
    IConfiguration configuration) : ControllerBase
{
    /// <summary>How provisioning is set up and what it has provisioned.</summary>
    [HttpGet]
    [Authorize(Policy = FlockPolicies.Administer)]
    [ProducesResponseType<ProvisioningStatus>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken cancellationToken) =>
        Ok(await tokens.StatusAsync(ScimService.ResolveProvider(registry, configuration), cancellationToken));

    [HttpGet("tokens")]
    [Authorize(Policy = FlockPolicies.ManageSecrets)]
    [ProducesResponseType<IReadOnlyList<ProvisioningTokenView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken) => Ok(await tokens.ListAsync(cancellationToken));

    /// <summary>Creates a provisioning token. The response is the only time its value is shown.</summary>
    [HttpPost("tokens")]
    [Authorize(Policy = FlockPolicies.ManageSecrets)]
    [ProducesResponseType<CreatedProvisioningToken>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateProvisioningTokenBody body, CancellationToken cancellationToken)
    {
        var result = await tokens.CreateAsync(SignedInPerson.From(User), body.Name, body.Days, cancellationToken);
        if (result.IsSuccess)
        {
            Response.Headers.CacheControl = "no-store";
            return StatusCode(StatusCodes.Status201Created, result.Value);
        }

        return Problem(
            statusCode: result.Error!.Code == AccessTokenErrors.FromToken ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest,
            title: "Token not created",
            detail: result.Error.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }

    [HttpDelete("tokens/{id:guid}")]
    [Authorize(Policy = FlockPolicies.ManageSecrets)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken cancellationToken) =>
        await tokens.RevokeAsync(SignedInPerson.From(User), id, cancellationToken)
            ? NoContent()
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "No such token");
}
