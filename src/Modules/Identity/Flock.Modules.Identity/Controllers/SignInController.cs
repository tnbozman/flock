using Flock.Modules.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Modules.Identity.Controllers;

/// <summary>Sign-in for the web app.</summary>
[ApiController]
[Route("api/v1")]
public sealed class SignInController(ISignInService service) : ControllerBase
{
    /// <summary>The identity providers people can sign in with. Public: the web app needs it before sign-in.</summary>
    [HttpGet("auth/providers")]
    [AllowAnonymous]
    [ProducesResponseType<IReadOnlyList<SignInProvider>>(StatusCodes.Status200OK)]
    public IActionResult Providers() => Ok(service.GetProviders());

    /// <summary>
    /// The signed-in person and their flock roles. Needs only a valid sign-in, not a role,
    /// so someone without one can see why they can't do anything yet.
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<UserProfile>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken) =>
        Ok(await service.RecordSignInAsync(SignedInPerson.From(User), cancellationToken));
}
