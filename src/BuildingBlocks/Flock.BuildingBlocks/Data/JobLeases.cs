using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.BuildingBlocks.Data;

/// <summary>
/// This running copy of flock. Many replicas can serve the same database; each has its own id,
/// so a scheduled job knows whether the lease on it is its own.
/// </summary>
/// <param name="Id">Unique to this process.</param>
public sealed record Replica(string Id)
{
    /// <summary>A new id for this process: the machine (the pod, in Kubernetes) and a random suffix.</summary>
    public static Replica New() => new($"{Environment.MachineName}/{Guid.NewGuid():N}");
}

/// <summary>
/// A lease on a scheduled job, so that it runs on one replica at a time however many are running.
/// The replica that holds it keeps it by claiming it again each round; if that replica goes away,
/// the lease runs out and another replica takes the job over.
/// </summary>
public interface IJobLease
{
    /// <summary>Claims <paramref name="job"/> for this replica for <paramref name="ttl"/>, or renews its own claim. False when another replica holds it.</summary>
    Task<bool> TryClaimAsync(string job, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Gives the lease up early, for example when the replica shuts down.</summary>
    Task ReleaseAsync(string job, CancellationToken cancellationToken);
}

/// <summary>One job's lease, kept in the schema of the module that owns the job.</summary>
public sealed class JobLeaseRecord
{
    public required string Job { get; set; }

    public required string Holder { get; set; }

    /// <summary>When the lease runs out, in Unix milliseconds, so every provider compares it the same way.</summary>
    public long ExpiresAtMs { get; set; }
}

public static class JobLeaseExtensions
{
    /// <summary>
    /// Adds a module's lease table to its model. Each module names its own, since SQLite (used in tests)
    /// has no schemas and every module's tables share one namespace there.
    /// </summary>
    public static ModelBuilder HasJobLeases(this ModelBuilder modelBuilder, string table)
    {
        modelBuilder.Entity<JobLeaseRecord>(e =>
        {
            e.ToTable(table);
            e.HasKey(x => x.Job);
            e.Property(x => x.Job).HasMaxLength(100);
            e.Property(x => x.Holder).HasMaxLength(200);
        });
        return modelBuilder;
    }

    /// <summary>
    /// Registers an <see cref="IJobLease"/> backed by <typeparamref name="TContext"/>, keyed by the
    /// module's schema, so each module's jobs lease from its own schema.
    /// </summary>
    public static IServiceCollection AddJobLeases<TContext>(this IServiceCollection services, string schema)
        where TContext : DbContext
    {
        services.AddKeyedScoped<IJobLease>(schema, (sp, _) => new JobLease(
            sp.GetRequiredService<TContext>(), sp.GetRequiredService<Replica>(), sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}

/// <summary>
/// Claims with one conditional UPDATE, so two replicas racing for an expired lease can't both win;
/// the first claim of a job inserts its row, and a duplicate insert loses on the primary key.
/// </summary>
internal sealed class JobLease(DbContext db, Replica replica, TimeProvider clock) : IJobLease
{
    public async Task<bool> TryClaimAsync(string job, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var nowMs = now.ToUnixTimeMilliseconds();
        var until = (now + ttl).ToUnixTimeMilliseconds();
        var leases = db.Set<JobLeaseRecord>();
        var claimed = await leases
            .Where(l => l.Job == job && (l.Holder == replica.Id || l.ExpiresAtMs <= nowMs))
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Holder, replica.Id).SetProperty(l => l.ExpiresAtMs, until), cancellationToken);
        if (claimed > 0)
        {
            return true;
        }

        if (await leases.AnyAsync(l => l.Job == job, cancellationToken))
        {
            return false;
        }

        var record = new JobLeaseRecord { Job = job, Holder = replica.Id, ExpiresAtMs = until };
        leases.Add(record);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // Another replica claimed it first.
            db.Entry(record).State = EntityState.Detached;
            return false;
        }
    }

    public Task ReleaseAsync(string job, CancellationToken cancellationToken) =>
        db.Set<JobLeaseRecord>()
            .Where(l => l.Job == job && l.Holder == replica.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAtMs, 0L), cancellationToken);
}
