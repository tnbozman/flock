using Flock.BuildingBlocks.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Flock.Host.Infrastructure;

/// <summary>
/// Chooses the EF Core provider from <c>Database:Provider</c> (<c>postgres</c> or
/// <c>sqlserver</c>) and gives every module its own migrations-history table in its schema.
/// Each provider's migrations live in their own assembly (<c>src/Migrations</c>).
/// </summary>
public sealed class DatabaseProvider(string provider, string connectionString) : IDatabaseConfigurator
{
    public const string PostgresMigrations = "Flock.Migrations.Postgres";
    public const string SqlServerMigrations = "Flock.Migrations.SqlServer";

    public string Provider { get; } = provider;

    public static DatabaseProvider FromConfiguration(IConfiguration configuration)
    {
        var provider = (configuration["Database:Provider"] ?? "postgres").ToLowerInvariant();
        var connectionString = configuration.GetConnectionString("Flock")
            ?? throw new InvalidOperationException("ConnectionStrings:Flock is not set.");
        return provider is "postgres" or "sqlserver"
            ? new DatabaseProvider(provider, connectionString)
            : throw new InvalidOperationException($"Database:Provider '{provider}' is not supported. Use postgres or sqlserver.");
    }

    public void Configure(DbContextOptionsBuilder options, string schema)
    {
        switch (Provider)
        {
            case "postgres":
                options.UseNpgsql(connectionString, o => o.MigrationsHistoryTable("__ef_migrations", schema).MigrationsAssembly(PostgresMigrations));
                break;
            case "sqlserver":
                options.UseSqlServer(connectionString, o => o.MigrationsHistoryTable("__ef_migrations", schema).MigrationsAssembly(SqlServerMigrations));
                break;
        }
    }

    /// <summary>
    /// Migrates a module's context. Until a module ships migrations for the chosen
    /// provider, its tables are created directly so the host still starts.
    /// </summary>
    public static async Task ApplySchemaAsync(DbContext context)
    {
        if (context.Database.GetMigrations().Any())
        {
            await context.Database.MigrateAsync();
            return;
        }

        var creator = context.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync())
        {
            await creator.CreateAsync();
        }

        try
        {
            await creator.CreateTablesAsync();
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or Npgsql.PostgresException)
        {
            // Tables already exist from an earlier start.
        }
    }
}
