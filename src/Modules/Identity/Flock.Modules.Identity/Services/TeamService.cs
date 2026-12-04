using System.Security.Cryptography;
using System.Text;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Identity.Data;
using Microsoft.Extensions.Logging;

namespace Flock.Modules.Identity.Services;

/// <summary>A team in a list.</summary>
public sealed record TeamSummary(Guid Id, string Name, string? ExternalId, int Members, DateTimeOffset CreatedAt);

/// <summary>A person in a team.</summary>
public sealed record TeamMemberView(Guid Id, string Name, string? Email, string? UserName, bool Active);

/// <summary>A team and its people.</summary>
public sealed record TeamDetail(Guid Id, string Name, string? ExternalId, IReadOnlyList<TeamMemberView> Members, bool CanManageTokens);

/// <summary>A provisioning token as a super admin sees it in a list. The token itself is never shown again.</summary>
public sealed record ProvisioningTokenView(Guid Id, string Name, string Prefix, string CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

/// <summary>A newly created provisioning token. <see cref="Token"/> is shown this once.</summary>
public sealed record CreatedProvisioningToken(Guid Id, string Name, string Prefix, DateTimeOffset ExpiresAt, string Token, string ScimEndpoint);

/// <summary>How provisioning is set up, for the Settings screen.</summary>
public sealed record ProvisioningStatus(
    string ScimPath,
    string? Provider,
    bool Configured,
    int People,
    int Teams,
    int LiveTokens,
    DateTimeOffset? LastProvisionedAt);

/// <summary>Stable error codes for teams and provisioning. Documented in <c>docs/errors.md</c>.</summary>
public static class TeamErrors
{
    public const string NotFound = "identity.team-not-found";
    public const string NotMember = "identity.not-in-team";
    public const string InvalidToken = "identity.invalid-token-request";
}

/// <summary>Teams, as the web app and other modules see them, and the tokens a team owns.</summary>
public interface ITeamService
{
    Task<IReadOnlyList<TeamSummary>> ListAsync(CancellationToken cancellationToken);

    Task<Result<TeamDetail>> GetAsync(SignedInPerson viewer, Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<TeamRef>> TeamsOfAsync(string provider, string subject, CancellationToken cancellationToken);

    Task<IReadOnlyList<PersonRef>> MembersAsync(IReadOnlyList<Guid> teamIds, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<AccessTokenView>>> ListTokensAsync(SignedInPerson person, Guid teamId, CancellationToken cancellationToken);

    Task<Result<CreatedAccessToken>> CreateTokenAsync(SignedInPerson person, Guid teamId, string? name, int days, CancellationToken cancellationToken, IReadOnlyList<string>? agentScopes = null);

    Task<Result<bool>> RevokeTokenAsync(SignedInPerson person, Guid teamId, Guid tokenId, CancellationToken cancellationToken);
}

internal sealed partial class TeamService(
    ITeamRepository teams,
    IUserRepository users,
    IAccessTokenRepository tokens,
    TimeProvider clock,
    ILogger<TeamService> logger) : ITeamService
{
    public async Task<IReadOnlyList<TeamSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var counts = await teams.MemberCountsAsync(cancellationToken);
        return (await teams.ListAsync(null, null, cancellationToken))
            .Select(t => new TeamSummary(t.Id, t.DisplayName, t.ExternalId, counts.GetValueOrDefault(t.Id), t.CreatedAt))
            .ToList();
    }

    public async Task<Result<TeamDetail>> GetAsync(SignedInPerson viewer, Guid id, CancellationToken cancellationToken)
    {
        if (await teams.FindAsync(id, cancellationToken) is not { } team)
        {
            return new Error(TeamErrors.NotFound, "No such team.");
        }

        var members = await teams.MembersAsync([id], cancellationToken);
        return new TeamDetail(
            team.Id,
            team.DisplayName,
            team.ExternalId,
            [.. members.Select(m => new TeamMemberView(m.Id, m.DisplayName, m.Email, m.UserName, m.Active))],
            await CanManageAsync(viewer, id, cancellationToken));
    }

    public async Task<IReadOnlyList<TeamRef>> TeamsOfAsync(string provider, string subject, CancellationToken cancellationToken)
    {
        // A team's token (CI, or the team's agent) acts for that team and no other.
        if (provider == AccessTokenService.TeamTokenProvider)
        {
            return Guid.TryParse(subject, out var teamId) && await teams.FindAsync(teamId, cancellationToken) is { } team ? [new TeamRef(team.Id, team.DisplayName)] : [];
        }

        return await users.FindAsync(provider, subject, cancellationToken) is { Active: true } user
            ? [.. (await teams.TeamsOfAsync(user.Id, cancellationToken)).Select(t => new TeamRef(t.Id, t.DisplayName))]
            : [];
    }

    public async Task<IReadOnlyList<PersonRef>> MembersAsync(IReadOnlyList<Guid> teamIds, CancellationToken cancellationToken) =>
        teamIds.Count == 0
            ? []
            : [.. (await teams.MembersAsync(teamIds, cancellationToken)).Where(u => u.Active).Select(u => new PersonRef($"{u.Provider}:{u.Subject}", u.DisplayName))];

    public async Task<Result<IReadOnlyList<AccessTokenView>>> ListTokensAsync(SignedInPerson person, Guid teamId, CancellationToken cancellationToken)
    {
        if (await AllowedAsync(person, teamId, cancellationToken) is { } error)
        {
            return error;
        }

        return (await tokens.ListForTeamAsync(teamId, cancellationToken))
            .Select(AccessTokenView.From)
            .ToList();
    }

    public async Task<Result<CreatedAccessToken>> CreateTokenAsync(SignedInPerson person, Guid teamId, string? name, int days, CancellationToken cancellationToken, IReadOnlyList<string>? agentScopes = null)
    {
        if (await AllowedAsync(person, teamId, cancellationToken) is { } error)
        {
            return error;
        }

        if (person.ViaAccessToken)
        {
            return new Error(AccessTokenErrors.FromToken, "Sign in to flock to create a token; a token can't create another.");
        }

        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || days is < 1 or > AccessTokenService.MaxDays)
        {
            return new Error(TeamErrors.InvalidToken, $"Give the token a name (up to 100 characters) and a lifetime of 1 to {AccessTokenService.MaxDays} days.");
        }

        // A team's agent (a shared one, such as the flock agent) is set up by the team's lead, and can do no more than they can.
        string? scopes = null;
        if (agentScopes is not null)
        {
            if (!person.Roles.Contains(FlockRoles.TeamLead))
            {
                return new Error(AccessTokenErrors.NotTeamLead, "Only a team lead in the team makes its agent tokens.");
            }

            var validated = AgentToken.Validate(agentScopes, person.Roles);
            if (!validated.IsSuccess)
            {
                return validated.Error!;
            }

            scopes = validated.Value;
        }

        var token = AccessTokenService.NewToken();
        var now = clock.GetUtcNow();
        var record = new AccessTokenRecord
        {
            Id = Guid.NewGuid(),
            OwnerProvider = person.Provider,
            OwnerSubject = person.Subject,
            OwnerName = person.DisplayName,
            Name = name,
            Prefix = token[..AccessTokenService.PrefixLength],
            Hash = AccessTokenService.Hash(token),
            CreatedAt = now,
            ExpiresAt = now.AddDays(days),
            TeamId = teamId,
            Agent = scopes is not null,
            Scopes = scopes,
        };
        await tokens.AddAsync(record, cancellationToken);
        LogTeamTokenCreated(logger, record.Id, teamId, person.Provider, person.Subject);
        return new CreatedAccessToken(record.Id, record.Name, record.Prefix, record.ExpiresAt, token) { Scopes = record.Agent ? AgentToken.Parse(scopes) : null };
    }

    public async Task<Result<bool>> RevokeTokenAsync(SignedInPerson person, Guid teamId, Guid tokenId, CancellationToken cancellationToken)
    {
        if (await AllowedAsync(person, teamId, cancellationToken) is { } error)
        {
            return error;
        }

        return await tokens.RevokeForTeamAsync(teamId, tokenId, clock.GetUtcNow(), cancellationToken);
    }

    /// <summary>A team's own people manage its tokens, and so do admins, who run flock.</summary>
    private async Task<bool> CanManageAsync(SignedInPerson person, Guid teamId, CancellationToken cancellationToken)
    {
        if (person.Roles.Any(r => FlockPolicies.Grants[FlockPolicies.Administer].Contains(r)))
        {
            return true;
        }

        return (await TeamsOfAsync(person.Provider, person.Subject, cancellationToken)).Any(t => t.Id == teamId);
    }

    private async Task<Error?> AllowedAsync(SignedInPerson person, Guid teamId, CancellationToken cancellationToken)
    {
        if (await teams.FindAsync(teamId, cancellationToken) is null)
        {
            return new Error(TeamErrors.NotFound, "No such team.");
        }

        return await CanManageAsync(person, teamId, cancellationToken)
            ? null
            : new Error(TeamErrors.NotMember, "Only the team's own people, or an admin, manage its tokens.");
    }

    [LoggerMessage(EventId = 4015, Level = LogLevel.Information, Message = "Team token {TokenId} created for team {TeamId} by {Provider}:{Subject}")]
    private static partial void LogTeamTokenCreated(ILogger logger, Guid tokenId, Guid teamId, string provider, string subject);
}

/// <summary>Provisioning tokens: what Entra ID's provisioning service puts in its Secret Token field.</summary>
public interface IProvisioningTokenService
{
    Task<Result<CreatedProvisioningToken>> CreateAsync(SignedInPerson person, string? name, int days, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProvisioningTokenView>> ListAsync(CancellationToken cancellationToken);

    Task<bool> RevokeAsync(SignedInPerson person, Guid id, CancellationToken cancellationToken);

    /// <summary>The id of a live provisioning token, or null for anything else.</summary>
    Task<Guid?> ValidateAsync(string token, CancellationToken cancellationToken);

    Task<ProvisioningStatus> StatusAsync(string? provider, CancellationToken cancellationToken);
}

internal sealed partial class ProvisioningTokenService(
    IProvisioningTokenRepository repository,
    IUserRepository users,
    ITeamRepository teams,
    TimeProvider clock,
    ILogger<ProvisioningTokenService> logger) : IProvisioningTokenService
{
    public const string TokenPrefix = "scim_";
    public const int MaxDays = 730;
    public const string ScimPath = "/scim/v2";
    private static readonly TimeSpan UseGranularity = TimeSpan.FromMinutes(5);

    public async Task<Result<CreatedProvisioningToken>> CreateAsync(SignedInPerson person, string? name, int days, CancellationToken cancellationToken)
    {
        if (person.ViaAccessToken)
        {
            return new Error(AccessTokenErrors.FromToken, "Sign in to flock to create a token; a token can't create another.");
        }

        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || days is < 1 or > MaxDays)
        {
            return new Error(TeamErrors.InvalidToken, $"Give the token a name (up to 100 characters) and a lifetime of 1 to {MaxDays} days.");
        }

        var token = TokenPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = clock.GetUtcNow();
        var record = new ProvisioningTokenRecord
        {
            Id = Guid.NewGuid(),
            Name = name,
            Prefix = token[..12],
            Hash = Hash(token),
            CreatedBy = person.DisplayName,
            CreatedAt = now,
            ExpiresAt = now.AddDays(days),
        };
        await repository.AddAsync(record, cancellationToken);
        LogCreated(logger, record.Id, person.Provider, person.Subject, record.ExpiresAt);
        return new CreatedProvisioningToken(record.Id, record.Name, record.Prefix, record.ExpiresAt, token, ScimPath);
    }

    public async Task<IReadOnlyList<ProvisioningTokenView>> ListAsync(CancellationToken cancellationToken) =>
        (await repository.ListAsync(cancellationToken))
            .Select(t => new ProvisioningTokenView(t.Id, t.Name, t.Prefix, t.CreatedBy, t.CreatedAt, t.ExpiresAt, t.LastUsedAt, t.RevokedAt))
            .ToList();

    public async Task<bool> RevokeAsync(SignedInPerson person, Guid id, CancellationToken cancellationToken)
    {
        var revoked = await repository.RevokeAsync(id, clock.GetUtcNow(), cancellationToken);
        if (revoked)
        {
            LogRevoked(logger, id, person.Provider, person.Subject);
        }

        return revoked;
    }

    public async Task<Guid?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal) || token.Length < 20 || token.Length > 128)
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

        return record.Id;
    }

    public async Task<ProvisioningStatus> StatusAsync(string? provider, CancellationToken cancellationToken)
    {
        var all = await repository.ListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        return new ProvisioningStatus(
            ScimPath,
            provider,
            provider is not null,
            (await users.ListProvisionedAsync(null, null, cancellationToken)).Count(u => u.Active),
            (await teams.ListAsync(null, null, cancellationToken)).Count,
            all.Count(t => t.RevokedAt is null && t.ExpiresAt > now),
            all.Max(t => t.LastUsedAt));
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [LoggerMessage(EventId = 4016, Level = LogLevel.Information, Message = "Provisioning token {TokenId} created by {Provider}:{Subject}, expires {ExpiresAt}")]
    private static partial void LogCreated(ILogger logger, Guid tokenId, string provider, string subject, DateTimeOffset expiresAt);

    [LoggerMessage(EventId = 4017, Level = LogLevel.Warning, Message = "Provisioning token {TokenId} revoked by {Provider}:{Subject}")]
    private static partial void LogRevoked(ILogger logger, Guid tokenId, string provider, string subject);
}
