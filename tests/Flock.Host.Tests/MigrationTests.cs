using Flock.Host.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Flock.Host.Tests;

/// <summary>
/// Every module's model has migrations for every supported database, so a schema change can't ship
/// without one. Nothing connects to a database here.
/// </summary>
public sealed class MigrationTests
{
    public static TheoryData<string, Type> Contexts()
    {
        var data = new TheoryData<string, Type>();
        // Every module's context, and the event outbox's.
        foreach (var context in ModuleCatalog.All
                     .SelectMany(m => m.GetType().Assembly.GetTypes())
                     .Where(t => typeof(DbContext).IsAssignableFrom(t) && !t.IsAbstract)
                     .Append(typeof(Flock.BuildingBlocks.Events.EventsDbContext)))
        {
            data.Add("postgres", context);
            data.Add("sqlserver", context);
        }

        return data;
    }

    private static DbContext Create(string provider, Type contextType)
    {
        var schema = (string)contextType.GetField("Schema")!.GetValue(null)!;
        var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(contextType))!;
        new DatabaseProvider(provider, provider == "postgres" ? "Host=unused" : "Server=unused").Configure(builder, schema);
        return (DbContext)Activator.CreateInstance(contextType, builder.Options)!;
    }

    [Theory]
    [MemberData(nameof(Contexts))]
    public void Every_module_has_migrations_that_match_its_model(string provider, Type contextType)
    {
        using var context = Create(provider, contextType);

        Assert.NotEmpty(context.GetService<IMigrationsAssembly>().Migrations);
        Assert.False(context.Database.HasPendingModelChanges(), $"{contextType.Name} has model changes with no {provider} migration. See docs/migrations.md.");
    }
}
