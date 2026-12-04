using System.Security.Claims;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Identity.Authentication;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Data;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Identity.Services;

/// <summary>A sign-in option the web app offers. Everything here is public by design.</summary>
public sealed record SignInProvider(string Name, string DisplayName, string Kind, string Authority, string ClientId, IReadOnlyList<string> Scopes);

/// <summary>The signed-in person as flock sees them.</summary>
public sealed record UserProfile(
    Guid Id,
    string DisplayName,
    string? Email,
    string Provider,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<TeamRef> Teams)
{
    /// <summary>For an agent token, what it may do (see <see cref="AgentScopes"/>); null for a person.</summary>
    public IReadOnlyList<string>? Scopes { get; init; }

    /// <summary>
    /// The policies the person's roles satisfy (see <see cref="FlockPolicies"/>), or, for an agent, those its scopes
    /// satisfy. The web app shows what these allow.
    /// </summary>
    public IReadOnlyList<string> Permissions => Scopes is null
        ? FlockPolicies.For(Roles)
        : [.. FlockPolicies.AgentScopesFor.Where(p => Scopes.Contains(p.Value)).Select(p => p.Key).Order(StringComparer.Ordinal)];
}

/// <summary>Who is signed in, taken from a principal flock has already mapped.</summary>
public sealed record SignedInPerson(
    string Provider,
    string Subject,
    string? Email,
    string DisplayName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Warnings)
{
    /// <summary>True when the person is using a personal access token rather than a sign-in.</summary>
    public bool ViaAccessToken { get; init; }

    /// <summary>For an agent token, its scopes; null for a person.</summary>
    public IReadOnlyList<string>? AgentScopes { get; init; }

    public static SignedInPerson From(ClaimsPrincipal principal)
    {
        var provider = principal.FindFirst(FlockClaimTypes.Provider)?.Value
            ?? throw new InvalidOperationException("The principal hasn't been mapped by flock.");
        var subject = principal.FindFirst(FlockClaimTypes.Subject)!.Value;
        return new SignedInPerson(
            provider,
            subject,
            principal.First("email", "preferred_username", "upn"),
            principal.DisplayNameOr(subject),
            principal.FindAll(FlockClaimTypes.Role).Select(c => c.Value).ToList(),
            principal.FindAll(FlockClaimTypes.Warning).Select(c => c.Value).ToList())
        {
            ViaAccessToken = principal.HasClaim(c => c.Type == FlockClaimTypes.AccessToken),
            AgentScopes = principal.HasClaim(c => c.Type == FlockClaimTypes.Agent) ? [.. principal.FindAll(FlockClaimTypes.Scope).Select(c => c.Value)] : null,
        };
    }
}

/// <summary>Sign-in options for the web app, and the record of who has signed in.</summary>
public interface ISignInService
{
    IReadOnlyList<SignInProvider> GetProviders();

    Task<UserProfile> RecordSignInAsync(SignedInPerson person, CancellationToken cancellationToken);
}

internal sealed partial class SignInService(
    IdentityProviderRegistry registry,
    IUserRepository users,
    IAccessTokenRepository tokens,
    ITeamRepository teams,
    IEventPublisher events,
    TimeProvider clock,
    ILogger<SignInService> logger) : ISignInService
{
    public const string EventSource = "/flock/identity";

    public IReadOnlyList<SignInProvider> GetProviders() =>
        registry.People
            .Select(p => new SignInProvider(p.Name, p.DisplayName, p.Kind.ToString().ToLowerInvariant(), p.Issuer, p.ClientId, p.Scopes))
            .ToList();

    public async Task<UserProfile> RecordSignInAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // An agent isn't a sign-in: it changes nobody's record, and shows whom it acts for and what it may do.
        if (person.AgentScopes is { } scopes)
        {
            var acting = await users.FindAsync(person.Provider, person.Subject, cancellationToken);
            var of = person.Provider == AccessTokenService.TeamTokenProvider ? [] : acting is { Active: true } ? await teams.TeamsOfAsync(acting.Id, cancellationToken) : [];
            return new UserProfile(acting?.Id ?? Guid.Empty, person.DisplayName, null, person.Provider, [], person.Warnings, [.. of.Select(t => new TeamRef(t.Id, t.DisplayName))]) { Scopes = scopes };
        }

        var (user, created) = await users.RecordSignInAsync(
            person.Provider, person.Subject, person.Email, person.DisplayName, clock.GetUtcNow(), cancellationToken);

        if (created)
        {
            LogRegistered(logger, user.Id, person.Provider);
            await events.PublishAsync(EventSource, new UserRegistered(user.Id, person.Provider, person.DisplayName), cancellationToken);
        }

        // Tokens stand in for a sign-in; someone the provider no longer gives a role loses them.
        if (person.Roles.Count == 0 && !person.ViaAccessToken
            && await tokens.RevokeAllAsync(person.Provider, person.Subject, clock.GetUtcNow(), cancellationToken) is > 0 and var revoked)
        {
            LogTokensRevoked(logger, revoked, person.Provider, person.Subject);
        }

        var memberOf = user.Active ? await teams.TeamsOfAsync(user.Id, cancellationToken) : [];
        return new UserProfile(user.Id, user.DisplayName, user.Email, user.Provider, person.Roles, person.Warnings, [.. memberOf.Select(t => new TeamRef(t.Id, t.DisplayName))]);
    }

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = "Registered user {UserId} on first sign-in from {Provider}")]
    private static partial void LogRegistered(ILogger logger, Guid userId, string provider);

    [LoggerMessage(EventId = 4007, Level = LogLevel.Warning, Message = "Revoked {Count} access tokens of {Provider}:{Subject}, who no longer has a flock role")]
    private static partial void LogTokensRevoked(ILogger logger, int count, string provider, string subject);
}
