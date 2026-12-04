using Flock.BuildingBlocks.Events;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Agents.Data;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Identity.Data;
using Flock.Modules.Insights.Data;
using Flock.Modules.Intake.Data;
using Flock.Modules.Notifications.Data;
using Flock.Modules.Review.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Flock.Migrations.SqlServer;

/// <summary>Lets <c>dotnet ef</c> build each module's context for SqlServer, with no database needed.</summary>
public static class DesignTimeFactories
{
    internal static DbContextOptions<T> Options<T>(string schema)
        where T : DbContext
    {
        var options = new DbContextOptionsBuilder<T>();
        options.UseSqlServer("Server=localhost", o => o.MigrationsHistoryTable("__ef_migrations", schema).MigrationsAssembly(typeof(DesignTimeFactories).Assembly.GetName().Name));
        return options.Options;
    }
}

public sealed class CatalogueFactory : IDesignTimeDbContextFactory<CatalogueDbContext>
{
    public CatalogueDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<CatalogueDbContext>(CatalogueDbContext.Schema));
}

public sealed class IdentityFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    public IdentityDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<IdentityDbContext>(IdentityDbContext.Schema));
}

public sealed class IntakeFactory : IDesignTimeDbContextFactory<IntakeDbContext>
{
    public IntakeDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<IntakeDbContext>(IntakeDbContext.Schema));
}

public sealed class ReviewFactory : IDesignTimeDbContextFactory<ReviewDbContext>
{
    public ReviewDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<ReviewDbContext>(ReviewDbContext.Schema));
}

public sealed class AdvisoriesFactory : IDesignTimeDbContextFactory<AdvisoriesDbContext>
{
    public AdvisoriesDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<AdvisoriesDbContext>(AdvisoriesDbContext.Schema));
}

public sealed class NotificationsFactory : IDesignTimeDbContextFactory<NotificationsDbContext>
{
    public NotificationsDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<NotificationsDbContext>(NotificationsDbContext.Schema));
}

public sealed class EventsFactory : IDesignTimeDbContextFactory<EventsDbContext>
{
    public EventsDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<EventsDbContext>(EventsDbContext.Schema));
}

public sealed class AssuranceFactory : IDesignTimeDbContextFactory<AssuranceDbContext>
{
    public AssuranceDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<AssuranceDbContext>(AssuranceDbContext.Schema));
}

public sealed class InsightsFactory : IDesignTimeDbContextFactory<InsightsDbContext>
{
    public InsightsDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<InsightsDbContext>(InsightsDbContext.Schema));
}

public sealed class AgentsFactory : IDesignTimeDbContextFactory<AgentsDbContext>
{
    public AgentsDbContext CreateDbContext(string[] args) => new(DesignTimeFactories.Options<AgentsDbContext>(AgentsDbContext.Schema));
}
