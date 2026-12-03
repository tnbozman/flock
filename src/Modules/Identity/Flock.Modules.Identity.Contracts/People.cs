using System.Security.Claims;

namespace Flock.Modules.Identity.Contracts;

/// <summary>
/// A person, as other modules record them on requests and decisions. <see cref="Id"/> is stable
/// (the identity provider's name and the person's subject there); <see cref="Name"/> is for display.
/// </summary>
public sealed record PersonRef(string Id, string Name)
{
    private static readonly string[] NameClaims = ["name", "preferred_username", "email"];

    /// <summary>The signed-in person, read from the claims flock added at sign-in.</summary>
    /// <exception cref="InvalidOperationException">The principal wasn't signed in through flock.</exception>
    public static PersonRef From(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var provider = principal.FindFirst(FlockClaimTypes.Provider)?.Value;
        var subject = principal.FindFirst(FlockClaimTypes.Subject)?.Value;
        if (string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(subject))
        {
            throw new InvalidOperationException("The principal wasn't signed in through flock.");
        }

        var name = NameClaims
            .Select(t => principal.FindFirst(t)?.Value)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? subject;
        return new PersonRef($"{provider}:{subject}", name);
    }
}
