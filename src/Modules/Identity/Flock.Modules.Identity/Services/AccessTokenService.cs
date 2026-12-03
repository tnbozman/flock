using System.Security.Cryptography;
using System.Text;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Identity.Data;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Identity.Services;

/// <summary>A token as its owner sees it in a list. The token itself is never shown again.</summary>
public sealed record AccessTokenView(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

/// <summary>A newly created token. <see cref="Token"/> is shown this once.</summary>
public sealed record CreatedAccessToken(Guid Id, string Name, string Prefix, DateTimeOffset ExpiresAt, string Token);

/// <summary>Who a valid token belongs to.</summary>
public sealed record TokenOwner(Guid TokenId, string Provider, string Subject, string Name);

/// <summary>Stable error codes for tokens. Documented in <c>docs/errors.md</c>.</summary>
public static class AccessTokenErrors
{
    public const string Invalid = "identity.invalid-token-request";
    public const string FromToken = "identity.token-from-token";
}

/// <summary>
/// Personal access tokens: what a package manager on a laptop puts in <c>.npmrc</c>. A token only
/// ever reads the flock (installs and status), lasts at most 90 days, and can be revoked.
/// </summary>
public interface IAccessTokenService
{
    Task<Result<CreatedAccessToken>> CreateAsync(SignedInPerson owner, string? name, int days, CancellationToken cancellationToken);

    Task<IReadOnlyList<AccessTokenView>> ListAsync(SignedInPerson owner, CancellationToken cancellationToken);

    Task<bool> RevokeAsync(SignedInPerson owner, Guid id, CancellationToken cancellationToken);

    /// <summary>The owner of a live token, or null for anything else: unknown, revoked, expired or malformed.</summary>
    Task<TokenOwner?> ValidateAsync(string token, CancellationToken cancellationToken);
}

internal sealed partial class AccessTokenService(
    IAccessTokenRepository repository,
    TimeProvider clock,
    ILogger<AccessTokenService> logger) : IAccessTokenService
{
    public const string TokenPrefix = "flock_";
    public const int MaxDays = 90;
    public const int PrefixLength = 12;
    private static readonly TimeSpan UseGranularity = TimeSpan.FromMinutes(5);

    public async Task<Result<CreatedAccessToken>> CreateAsync(SignedInPerson owner, string? name, int days, CancellationToken cancellationToken)
    {
        if (owner.ViaAccessToken)
        {
            return new Error(AccessTokenErrors.FromToken, "Sign in to flock to create a token; a token can't create another.");
        }

        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || days is < 1 or > MaxDays)
        {
            return new Error(AccessTokenErrors.Invalid, $"Give the token a name (up to 100 characters) and a lifetime of 1 to {MaxDays} days.");
        }

        var token = NewToken();
        var now = clock.GetUtcNow();
        var record = new AccessTokenRecord
        {
            Id = Guid.NewGuid(),
            OwnerProvider = owner.Provider,
            OwnerSubject = owner.Subject,
            OwnerName = owner.DisplayName,
            Name = name,
            Prefix = token[..PrefixLength],
            Hash = Hash(token),
            CreatedAt = now,
            ExpiresAt = now.AddDays(days),
        };
        await repository.AddAsync(record, cancellationToken);
        LogCreated(logger, record.Id, owner.Provider, owner.Subject, record.ExpiresAt);
        return new CreatedAccessToken(record.Id, record.Name, record.Prefix, record.ExpiresAt, token);
    }

    public async Task<IReadOnlyList<AccessTokenView>> ListAsync(SignedInPerson owner, CancellationToken cancellationToken) =>
        (await repository.ListAsync(owner.Provider, owner.Subject, cancellationToken))
            .Select(t => new AccessTokenView(t.Id, t.Name, t.Prefix, t.CreatedAt, t.ExpiresAt, t.LastUsedAt, t.RevokedAt))
            .ToList();

    public async Task<bool> RevokeAsync(SignedInPerson owner, Guid id, CancellationToken cancellationToken)
    {
        var revoked = await repository.RevokeAsync(owner.Provider, owner.Subject, id, clock.GetUtcNow(), cancellationToken);
        if (revoked)
        {
            LogRevoked(logger, id, owner.Provider, owner.Subject);
        }

        return revoked;
    }

    public async Task<TokenOwner?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal) || token.Length < PrefixLength + 8 || token.Length > 128)
        {
            return null;
        }

        var record = await repository.FindByHashAsync(Hash(token), cancellationToken);
        var now = clock.GetUtcNow();
        if (record is null || record.RevokedAt is not null || record.ExpiresAt <= now)
        {
            return null;
        }

        if (record.LastUsedAt is null || now - record.LastUsedAt > UseGranularity)
        {
            await repository.MarkUsedAsync(record.Id, now, cancellationToken);
        }

        // A team's token acts for the team, not for the person who happened to create it.
        return record.TeamId is { } team
            ? new TokenOwner(record.Id, TeamTokenProvider, team.ToString(), $"{record.Name} (team token)")
            : new TokenOwner(record.Id, record.OwnerProvider, record.OwnerSubject, record.OwnerName);
    }

    /// <summary>The provider name a team token signs in under; its subject is the team's id.</summary>
    public const string TeamTokenProvider = "flock-team";

    internal static string NewToken() =>
        TokenPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // The token has 256 random bits, so a fast hash is enough: there is nothing to brute-force.
    internal static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [LoggerMessage(EventId = 4005, Level = LogLevel.Information, Message = "Access token {TokenId} created for {Provider}:{Subject}, expires {ExpiresAt}")]
    private static partial void LogCreated(ILogger logger, Guid tokenId, string provider, string subject, DateTimeOffset expiresAt);

    [LoggerMessage(EventId = 4006, Level = LogLevel.Information, Message = "Access token {TokenId} of {Provider}:{Subject} revoked")]
    private static partial void LogRevoked(ILogger logger, Guid tokenId, string provider, string subject);
}
