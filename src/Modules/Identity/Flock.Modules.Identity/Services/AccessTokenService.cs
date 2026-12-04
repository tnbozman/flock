using System.Security.Cryptography;
using System.Text;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Data;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Identity.Services;

/// <summary>
/// A token as its owner sees it in a list. The token itself is never shown again. <c>Scopes</c> is set for an agent
/// token (see <see cref="AgentScopes"/>), and null for a personal or CI token.
/// </summary>
public sealed record AccessTokenView(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt)
{
    public IReadOnlyList<string>? Scopes { get; init; }

    public bool Agent => Scopes is not null;

    internal static AccessTokenView From(AccessTokenRecord t) =>
        new(t.Id, t.Name, t.Prefix, t.CreatedAt, t.ExpiresAt, t.LastUsedAt, t.RevokedAt) { Scopes = t.Agent ? AgentToken.Parse(t.Scopes) : null };
}

/// <summary>A newly created token. <see cref="Token"/> is shown this once.</summary>
public sealed record CreatedAccessToken(Guid Id, string Name, string Prefix, DateTimeOffset ExpiresAt, string Token)
{
    /// <summary>For an agent token, what it may do.</summary>
    public IReadOnlyList<string>? Scopes { get; init; }
}

/// <summary>What an agent token is: its name and scopes.</summary>
public sealed record AgentToken(string Name, IReadOnlyList<string> Scopes)
{
    /// <summary>The scopes stored on a token, in a stable order. Unknown words are dropped; read is always there.</summary>
    internal static IReadOnlyList<string> Parse(string? scopes)
    {
        var words = (scopes ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return [.. AgentScopes.All.Where(s => s == AgentScopes.Read || words.Contains(s))];
    }

    /// <summary>
    /// Checks the scopes a person ticked for a new agent token: only known scopes, and only what the person may do
    /// themselves, so no token can do more than its maker. Read is always added.
    /// </summary>
    internal static Result<string> Validate(IReadOnlyList<string>? requested, IReadOnlyList<string> roles)
    {
        var scopes = (requested ?? []).Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0).Append(AgentScopes.Read).Distinct(StringComparer.Ordinal).ToList();
        if (scopes.FirstOrDefault(s => !AgentScopes.All.Contains(s)) is { } unknown)
        {
            return new Error(AccessTokenErrors.InvalidScope, $"An agent token can read, request and add notes, nothing else; \"{unknown}\" isn't a scope. A person always approves, rejects and assesses.");
        }

        var policies = FlockPolicies.For(roles);
        foreach (var (policy, scope) in FlockPolicies.AgentScopesFor)
        {
            if (scope != AgentScopes.Read && scopes.Contains(scope) && !policies.Contains(policy))
            {
                return new Error(AccessTokenErrors.ScopeNotHeld, $"You can't give an agent the {scope} scope: your own roles don't let you {(scope == AgentScopes.Request ? "ask for packages" : "add notes")}.");
            }
        }

        return string.Join(' ', Parse(string.Join(' ', scopes)));
    }
}

/// <summary>Who a valid token belongs to. <c>Agent</c> is set for an agent token.</summary>
public sealed record TokenOwner(Guid TokenId, string Provider, string Subject, string Name, AgentToken? Agent = null);

/// <summary>Stable error codes for tokens. Documented in <c>docs/errors.md</c>.</summary>
public static class AccessTokenErrors
{
    public const string Invalid = "identity.invalid-token-request";
    public const string FromToken = "identity.token-from-token";

    /// <summary>An agent token was asked for with a scope that doesn't exist (only read, request and note do).</summary>
    public const string InvalidScope = "identity.invalid-agent-scope";

    /// <summary>An agent token was asked for with a scope its maker doesn't hold themselves.</summary>
    public const string ScopeNotHeld = "identity.agent-scope-not-held";

    /// <summary>A team agent token was asked for by someone who doesn't lead the team.</summary>
    public const string NotTeamLead = "identity.agent-token-needs-team-lead";
}

/// <summary>
/// Personal access tokens: what a package manager on a laptop puts in <c>.npmrc</c>. A token only
/// ever reads the flock (installs and status), lasts at most 90 days, and can be revoked. An agent token
/// (agent scopes given) is for an assistant or the flock agent: it reads, and, if ticked,
/// requests and adds notes; it never decides.
/// </summary>
public interface IAccessTokenService
{
    Task<Result<CreatedAccessToken>> CreateAsync(SignedInPerson owner, string? name, int days, CancellationToken cancellationToken, IReadOnlyList<string>? agentScopes = null);

    Task<IReadOnlyList<AccessTokenView>> ListAsync(SignedInPerson owner, CancellationToken cancellationToken);

    Task<bool> RevokeAsync(SignedInPerson owner, Guid id, CancellationToken cancellationToken);

    /// <summary>The owner of a live token, or null for anything else: unknown, revoked, expired or malformed.</summary>
    Task<TokenOwner?> ValidateAsync(string token, CancellationToken cancellationToken);
}

internal sealed partial class AccessTokenService(
    IAccessTokenRepository repository,
    ITeamRepository teams,
    TimeProvider clock,
    ILogger<AccessTokenService> logger) : IAccessTokenService
{
    public const string TokenPrefix = "flock_";
    public const int MaxDays = 90;
    public const int PrefixLength = 12;
    private static readonly TimeSpan UseGranularity = TimeSpan.FromMinutes(5);

    public async Task<Result<CreatedAccessToken>> CreateAsync(SignedInPerson owner, string? name, int days, CancellationToken cancellationToken, IReadOnlyList<string>? agentScopes = null)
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

        string? scopes = null;
        if (agentScopes is not null)
        {
            var validated = AgentToken.Validate(agentScopes, owner.Roles);
            if (!validated.IsSuccess)
            {
                return validated.Error!;
            }

            scopes = validated.Value;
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
            Agent = scopes is not null,
            Scopes = scopes,
        };
        await repository.AddAsync(record, cancellationToken);
        LogCreated(logger, record.Id, owner.Provider, owner.Subject, record.ExpiresAt);
        return new CreatedAccessToken(record.Id, record.Name, record.Prefix, record.ExpiresAt, token) { Scopes = record.Agent ? AgentToken.Parse(scopes) : null };
    }

    public async Task<IReadOnlyList<AccessTokenView>> ListAsync(SignedInPerson owner, CancellationToken cancellationToken) =>
        (await repository.ListAsync(owner.Provider, owner.Subject, cancellationToken))
            .Select(AccessTokenView.From)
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
        if (!record.Agent)
        {
            return record.TeamId is { } team
                ? new TokenOwner(record.Id, TeamTokenProvider, team.ToString(), $"{record.Name} (team token)")
                : new TokenOwner(record.Id, record.OwnerProvider, record.OwnerSubject, record.OwnerName);
        }

        // An agent says whom it acts for: its person, or its team by name.
        var agent = new AgentToken(record.Name, AgentToken.Parse(record.Scopes));
        return record.TeamId is { } teamId
            ? new TokenOwner(record.Id, TeamTokenProvider, teamId.ToString(), $"team {(await teams.FindAsync(teamId, cancellationToken))?.DisplayName ?? teamId.ToString()}", agent)
            : new TokenOwner(record.Id, record.OwnerProvider, record.OwnerSubject, record.OwnerName, agent);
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
