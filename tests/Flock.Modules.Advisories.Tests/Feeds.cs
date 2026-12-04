using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Advisories.Integration;
using Flock.Modules.Advisories.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Advisories.Tests;

/// <summary>
/// The Advisories services wired to the recorded feeds, an in-memory database and a fake mediator
/// standing in for the Catalogue.
/// </summary>
public abstract class Feeds : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private ServiceProvider _feeds = null!;

    internal RecordedUpstream Upstream { get; } = RecordedUpstream.Advisories();

    internal FakeTimeProvider Clock { get; } = Tests.Clock.At();

    internal FakeSender Sender { get; } = new();

    internal FakeEvents Events { get; } = new();

    internal AdvisoriesDbContext Db { get; private set; } = null!;

    internal AdvisoriesOptions Options { get; } = new() { Osv = new("https://osv.test/"), KnownExploited = new("https://kev.test" + RecordedUpstream.KevPath), Epss = new("https://epss.test/") };

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        Db = new AdvisoriesDbContext(new DbContextOptionsBuilder<AdvisoriesDbContext>().UseSqlite(_connection).Options);
        await Db.Database.EnsureCreatedAsync();

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddLogging();
        new AdvisoriesModule().Register(services, new ConfigurationBuilder().Build());
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(Options));
        foreach (var name in new[] { OsvDatabase.HttpClientName, KnownExploitedCatalog.HttpClientName, EpssScores.HttpClientName })
        {
            services.Configure<HttpClientFactoryOptions>(name, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = Upstream));
        }

        _feeds = services.BuildServiceProvider();
        Sender.Answer<AcceptRisk, Result<PackageState>>(_ => PackageState.Approved);
    }

    public async Task DisposeAsync()
    {
        await _feeds.DisposeAsync();
        await Db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    internal IVulnerabilityDatabase Osv => _feeds.GetRequiredService<IVulnerabilityDatabase>();

    internal IKnownExploitedCatalog Kev => _feeds.GetRequiredService<IKnownExploitedCatalog>();

    internal AdvisoryService Advisories() =>
        new(Osv, Kev, _feeds.GetRequiredService<IExploitPrediction>(), new AssessmentRepository(Db), new NoticeRepository(Db), Sender, Events, Clock, NullLogger<AdvisoryService>.Instance);

    internal AssessmentService Assessments() =>
        new(Advisories(), new AssessmentRepository(Db), Sender, Events, Clock, Microsoft.Extensions.Options.Options.Create(Options), NullLogger<AssessmentService>.Instance);
}
