using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Flock.Host.Infrastructure;

/// <summary>
/// Ready only when every module's database answers. flock keeps no state of its own, so a replica
/// that can't reach the database can't decide anything and should get no traffic.
/// </summary>
internal sealed class DatabaseReadiness(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        foreach (var options in scope.ServiceProvider.GetServices<DbContextOptions>())
        {
            var db = (DbContext)scope.ServiceProvider.GetRequiredService(options.ContextType);
            if (!await db.Database.CanConnectAsync(cancellationToken))
            {
                return HealthCheckResult.Unhealthy($"{options.ContextType.Name} can't reach its database.");
            }
        }

        return HealthCheckResult.Healthy();
    }
}

/// <summary>
/// Not ready once the replica starts shutting down, so the load balancer stops sending it requests
/// while it finishes the ones it has (see <c>Host:ShutdownTimeout</c>).
/// </summary>
internal sealed class ShutdownReadiness(IHostApplicationLifetime lifetime) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(lifetime.ApplicationStopping.IsCancellationRequested
            ? HealthCheckResult.Unhealthy("Shutting down.")
            : HealthCheckResult.Healthy());
}
