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
    IReadOnlyList<string> Warnings);

/// <summary>Who is signed in, taken from a principal flock has already mapped.</summary>
public sealed record SignedInPerson(
    string Provider,
    string Subject,
    string? Email,
    string DisplayName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Warnings)
{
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
            principal.FindAll(FlockClaimTypes.Warning).Select(c => c.Value).ToList());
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
    IEventPublisher events,
    TimeProvider clock,
    ILogger<SignInService> logger) : ISignInService
{
    public const string EventSource = "/flock/identity";

    public IReadOnlyList<SignInProvider> GetProviders() =>
        registry.All
            .Select(p => new SignInProvider(p.Name, p.DisplayName, p.Kind.ToString().ToLowerInvariant(), p.Issuer, p.ClientId, p.Scopes))
            .ToList();

    public async Task<UserProfile> RecordSignInAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        var (user, created) = await users.RecordSignInAsync(
            person.Provider, person.Subject, person.Email, person.DisplayName, clock.GetUtcNow(), cancellationToken);

        if (created)
        {
            LogRegistered(logger, user.Id, person.Provider);
            await events.PublishAsync(EventSource, new UserRegistered(user.Id, person.Provider, person.DisplayName), cancellationToken);
        }

        return new UserProfile(user.Id, user.DisplayName, user.Email, user.Provider, person.Roles, person.Warnings);
    }

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = "Registered user {UserId} on first sign-in from {Provider}")]
    private static partial void LogRegistered(ILogger logger, Guid userId, string provider);
}
