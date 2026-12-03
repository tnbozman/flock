using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Identity.Data;

/// <summary>Data access for people. Services use this, never the DbContext directly.</summary>
public interface IUserRepository
{
    /// <summary>Records a sign-in, creating the person the first time. <c>Created</c> is true only then.</summary>
    Task<(UserRecord User, bool Created)> RecordSignInAsync(
        string provider, string subject, string? email, string displayName, DateTimeOffset now, CancellationToken cancellationToken);
}

internal sealed class UserRepository(IdentityDbContext db) : IUserRepository
{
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
