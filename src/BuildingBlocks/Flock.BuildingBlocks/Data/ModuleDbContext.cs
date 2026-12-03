using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.BuildingBlocks.Data;

/// <summary>
/// Chooses the database provider. Implemented by the host so that modules stay
/// provider-agnostic and never reference Npgsql or SQL Server directly.
/// </summary>
public interface IDatabaseConfigurator
{
    /// <summary>Configures <paramref name="options"/> for a module that owns <paramref name="schema"/>.</summary>
    void Configure(DbContextOptionsBuilder options, string schema);
}

public static class ModuleDbContextExtensions
{
    /// <summary>Registers a module's DbContext against its own schema.</summary>
    public static IServiceCollection AddModuleDbContext<TContext>(this IServiceCollection services, string schema)
        where TContext : DbContext
    {
        services.AddDbContext<TContext>((sp, options) =>
            sp.GetRequiredService<IDatabaseConfigurator>().Configure(options, schema));
        return services;
    }
}
