using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Identity.Data;

/// <summary>Data access for people. Services use this, never the DbContext directly.</summary>
public interface IUserRepository
{
    /// <summary>Records a sign-in, creating the person the first time. <c>Created</c> is true only then.</summary>
    Task<(UserRecord User, bool Created)> RecordSignInAsync(
        string provider, string subject, string? email, string displayName, DateTimeOffset now, CancellationToken cancellationToken);

    Task<UserRecord?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task<UserRecord?> FindAsync(string provider, string subject, CancellationToken cancellationToken);

    /// <summary>People SCIM provisioned, optionally only those with this user name or subject (external id).</summary>
    Task<IReadOnlyList<UserRecord>> ListProvisionedAsync(string? userName, string? subject, CancellationToken cancellationToken);

    /// <summary>True when the person was deactivated by provisioning. Unknown people aren't.</summary>
    Task<bool> IsDeactivatedAsync(string provider, string subject, CancellationToken cancellationToken);

    Task AddAsync(UserRecord user, CancellationToken cancellationToken);

    /// <summary>Saves changes to people this repository returned.</summary>
    Task SaveAsync(CancellationToken cancellationToken);
}

internal sealed class UserRepository(IdentityDbContext db) : IUserRepository
{
    public Task<UserRecord?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(u => u.Id == id, cancellationToken);

    public Task<UserRecord?> FindAsync(string provider, string subject, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(u => u.Provider == provider && u.Subject == subject, cancellationToken);

    public async Task<IReadOnlyList<UserRecord>> ListProvisionedAsync(string? userName, string? subject, CancellationToken cancellationToken)
    {
        var query = db.Users.Where(u => u.ProvisionedAt != null);
        if (userName is not null)
        {
            // User names are stored lower case (SCIM compares them case-insensitively).
            var lower = userName.ToLowerInvariant();
            query = query.Where(u => u.UserName == lower);
        }

        if (subject is not null)
        {
            query = query.Where(u => u.Subject == subject);
        }

        return (await query.ToListAsync(cancellationToken)).OrderBy(u => u.UserName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Task<bool> IsDeactivatedAsync(string provider, string subject, CancellationToken cancellationToken) =>
        db.Users.AnyAsync(u => u.Provider == provider && u.Subject == subject && !u.Active, cancellationToken);

    public async Task AddAsync(UserRecord user, CancellationToken cancellationToken)
    {
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public async Task<(UserRecord User, bool Created)> RecordSignInAsync(
        string provider, string subject, string? email, string displayName, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await db.Users.SingleOrDefaultAsync(u => u.Provider == provider && u.Subject == subject, cancellationToken);
        if (existing is not null)
        {
            existing.Email = email;
            existing.DisplayName = displayName;
            existing.LastSeenAt = now;
            await db.SaveChangesAsync(cancellationToken);
            return (existing, false);
        }

        var user = new UserRecord
        {
            Id = Guid.NewGuid(),
            Provider = provider,
            Subject = subject,
            Email = email,
            DisplayName = displayName,
            FirstSeenAt = now,
            LastSeenAt = now,
        };
        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return (user, true);
        }
        catch (DbUpdateException)
        {
            // Two first sign-ins raced; the other one created the person.
            db.Entry(user).State = EntityState.Detached;
            var winner = await db.Users.SingleAsync(u => u.Provider == provider && u.Subject == subject, cancellationToken);
            return (winner, false);
        }
    }
}
