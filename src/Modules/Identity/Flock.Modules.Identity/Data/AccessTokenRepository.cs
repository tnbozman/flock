using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Identity.Data;

/// <summary>Data access for personal access tokens. Services use this, never the DbContext directly.</summary>
public interface IAccessTokenRepository
{
    Task AddAsync(AccessTokenRecord token, CancellationToken cancellationToken);

    Task<AccessTokenRecord?> FindByHashAsync(string hash, CancellationToken cancellationToken);

    /// <summary>A person's tokens, including revoked and expired ones.</summary>
    Task<IReadOnlyList<AccessTokenRecord>> ListAsync(string provider, string subject, CancellationToken cancellationToken);

    /// <summary>Revokes one of a person's tokens. False when they have no such live token.</summary>
    Task<bool> RevokeAsync(string provider, string subject, Guid id, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Revokes every live token a person has. Returns how many.</summary>
    Task<int> RevokeAllAsync(string provider, string subject, DateTimeOffset at, CancellationToken cancellationToken);

    Task MarkUsedAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken);
}

internal sealed class AccessTokenRepository(IdentityDbContext db) : IAccessTokenRepository
{
    public async Task AddAsync(AccessTokenRecord token, CancellationToken cancellationToken)
    {
        db.AccessTokens.Add(token);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<AccessTokenRecord?> FindByHashAsync(string hash, CancellationToken cancellationToken) =>
        db.AccessTokens.AsNoTracking().SingleOrDefaultAsync(t => t.Hash == hash, cancellationToken);

    public async Task<IReadOnlyList<AccessTokenRecord>> ListAsync(string provider, string subject, CancellationToken cancellationToken) =>
        (await db.AccessTokens.AsNoTracking()
            .Where(t => t.OwnerProvider == provider && t.OwnerSubject == subject)
            .ToListAsync(cancellationToken))
        .OrderByDescending(t => t.CreatedAt)
        .ToList();

    public async Task<bool> RevokeAsync(string provider, string subject, Guid id, DateTimeOffset at, CancellationToken cancellationToken) =>
        await db.AccessTokens
            .Where(t => t.Id == id && t.OwnerProvider == provider && t.OwnerSubject == subject && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, at), cancellationToken) == 1;

    public Task<int> RevokeAllAsync(string provider, string subject, DateTimeOffset at, CancellationToken cancellationToken) =>
        db.AccessTokens
            .Where(t => t.OwnerProvider == provider && t.OwnerSubject == subject && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, at), cancellationToken);

    public Task MarkUsedAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken) =>
        db.AccessTokens.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, at), cancellationToken);
}
