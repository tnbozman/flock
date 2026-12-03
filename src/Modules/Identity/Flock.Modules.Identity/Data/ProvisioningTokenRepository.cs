using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Identity.Data;

/// <summary>Data access for provisioning tokens. Services use this, never the DbContext directly.</summary>
public interface IProvisioningTokenRepository
{
    Task AddAsync(ProvisioningTokenRecord token, CancellationToken cancellationToken);

    Task<ProvisioningTokenRecord?> FindByHashAsync(string hash, CancellationToken cancellationToken);

    /// <summary>Every provisioning token, newest first, including revoked and expired ones.</summary>
    Task<IReadOnlyList<ProvisioningTokenRecord>> ListAsync(CancellationToken cancellationToken);

    Task<bool> RevokeAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken);

    Task MarkUsedAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken);
}

internal sealed class ProvisioningTokenRepository(IdentityDbContext db) : IProvisioningTokenRepository
{
    public async Task AddAsync(ProvisioningTokenRecord token, CancellationToken cancellationToken)
    {
        db.ProvisioningTokens.Add(token);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<ProvisioningTokenRecord?> FindByHashAsync(string hash, CancellationToken cancellationToken) =>
        db.ProvisioningTokens.AsNoTracking().SingleOrDefaultAsync(t => t.Hash == hash, cancellationToken);

    public async Task<IReadOnlyList<ProvisioningTokenRecord>> ListAsync(CancellationToken cancellationToken) =>
        (await db.ProvisioningTokens.AsNoTracking().ToListAsync(cancellationToken)).OrderByDescending(t => t.CreatedAt).ToList();

    public async Task<bool> RevokeAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken) =>
        await db.ProvisioningTokens.Where(t => t.Id == id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, at), cancellationToken) == 1;

    public Task MarkUsedAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken) =>
        db.ProvisioningTokens.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, at), cancellationToken);
}
