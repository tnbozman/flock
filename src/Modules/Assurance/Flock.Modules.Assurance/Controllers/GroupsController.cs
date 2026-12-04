using Flock.BuildingBlocks.Results;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Assurance.Controllers;

/// <summary>
/// Groups: applications (projects that ship as one product) and portfolios of them. Everyone with a role sees
/// them; admins create, move and delete them, and a team lead manages their own team's applications.
/// </summary>
[ApiController]
[Route("api/v1/groups")]
[Authorize(Policy = FlockPolicies.ReadFlock)]
public sealed class GroupsController(IGroupService groups) : ControllerBase
{
    /// <summary>Every group, with its projects, repositories and whether you may change it.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<GroupView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken) => Ok(await groups.ListAsync(Actor(), cancellationToken));

    /// <summary>One group.</summary>
    [HttpGet("{key}")]
    [ProducesResponseType<GroupView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(string key, CancellationToken cancellationToken) =>
        Answer(await groups.GetAsync(Actor(), key, cancellationToken), Ok);

    /// <summary>Creates a group. Admins only.</summary>
    [HttpPost]
    [Authorize(Policy = FlockPolicies.Administer)]
    [ProducesResponseType<GroupView>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] GroupInput input, CancellationToken cancellationToken) =>
        Answer(await groups.CreateAsync(Actor(), input, cancellationToken), view => Created($"/api/v1/groups/{Uri.EscapeDataString(view.Key)}", view));

    /// <summary>Changes a group. Admins change anything; a team lead changes their own team's applications, but not their owner or portfolio.</summary>
    [HttpPut("{key}")]
    [ProducesResponseType<GroupView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(string key, [FromBody] GroupInput input, CancellationToken cancellationToken) =>
        Answer(await groups.UpdateAsync(Actor(), key, input, cancellationToken), Ok);

    /// <summary>Deletes a group that holds no other groups. Admins only.</summary>
    [HttpDelete("{key}")]
    [Authorize(Policy = FlockPolicies.Administer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(string key, CancellationToken cancellationToken) =>
        Answer(await groups.DeleteAsync(Actor(), key, cancellationToken), _ => NoContent());

    private GroupActor Actor()
    {
        var policies = FlockPolicies.For(User.FindAll(FlockClaimTypes.Role).Select(c => c.Value));
        return new GroupActor(PersonRef.From(User), policies.Contains(FlockPolicies.Administer), policies.Contains(FlockPolicies.Review));
    }

    private IActionResult Answer<T>(Result<T> result, Func<T, IActionResult> ok)
    {
        if (result.IsSuccess)
        {
            return ok(result.Value!);
        }

        var status = result.Error!.Code switch
        {
            AssuranceErrors.GroupNotFound => StatusCodes.Status404NotFound,
            AssuranceErrors.GroupForbidden => StatusCodes.Status403Forbidden,
            AssuranceErrors.GroupExists or AssuranceErrors.GroupNotEmpty => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };
        return Problem(statusCode: status, title: "Group not changed", detail: result.Error.Message,
            type: $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{result.Error.Code}");
    }
}
