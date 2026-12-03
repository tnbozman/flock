using Flock.BuildingBlocks.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Flock.BuildingBlocks.Tests;

/// <summary>Sprint 8: a scheduled job runs on one replica at a time, and moves on when that replica goes away.</summary>
public sealed class JobLeaseTests : IAsyncLifetime
{
    private const string Job = "test.job";
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));

    private sealed class LeaseDb(DbContextOptions<LeaseDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.HasJobLeases("job_leases");
    }

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var db = Db();
        await db.Database.EnsureCreatedAsync();
    }

    public Task DisposeAsync() => _connection.DisposeAsync().AsTask();

    private LeaseDb Db() => new(new DbContextOptionsBuilder<LeaseDb>().UseSqlite(_connection).Options);

    /// <summary>One replica: its own container, as each pod has.</summary>
    private IJobLease Replica(string id)
    {
        var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(_clock)
            .AddSingleton(new Replica(id))
            .AddScoped(_ => Db());
        services.AddJobLeases<LeaseDb>("test");
        return services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredKeyedService<IJobLease>("test");
    }

    [Fact]
    public async Task One_replica_holds_a_job_and_keeps_it_by_claiming_it_again()
    {
        var a = Replica("a");
        var b = Replica("b");

        Assert.True(await a.TryClaimAsync(Job, Hour, CancellationToken.None));
        Assert.False(await b.TryClaimAsync(Job, Hour, CancellationToken.None));

        _clock.Advance(TimeSpan.FromMinutes(50));
        Assert.True(await a.TryClaimAsync(Job, Hour, CancellationToken.None));
        _clock.Advance(TimeSpan.FromMinutes(50));
        Assert.False(await b.TryClaimAsync(Job, Hour, CancellationToken.None));
    }

    [Fact]
    public async Task When_the_holder_goes_away_another_replica_takes_the_job_once_the_lease_runs_out()
    {
        var a = Replica("a");
        var b = Replica("b");
        Assert.True(await a.TryClaimAsync(Job, Hour, CancellationToken.None));

        _clock.Advance(Hour);

        Assert.True(await b.TryClaimAsync(Job, Hour, CancellationToken.None));
        Assert.False(await a.TryClaimAsync(Job, Hour, CancellationToken.None));
    }

    [Fact]
    public async Task A_released_job_can_be_taken_at_once()
    {
        var a = Replica("a");
        var b = Replica("b");
        Assert.True(await a.TryClaimAsync(Job, Hour, CancellationToken.None));

        await b.ReleaseAsync(Job, CancellationToken.None); // not b's to give up: nothing happens
        Assert.False(await b.TryClaimAsync(Job, Hour, CancellationToken.None));

        await a.ReleaseAsync(Job, CancellationToken.None);
        Assert.True(await b.TryClaimAsync(Job, Hour, CancellationToken.None));
    }

    [Fact]
    public async Task Replicas_racing_for_a_new_job_get_exactly_one_holder()
    {
        var replicas = Enumerable.Range(0, 8).Select(i => Replica($"r{i}")).ToList();

        var won = 0;
        foreach (var replica in replicas)
        {
            won += await replica.TryClaimAsync(Job, Hour, CancellationToken.None) ? 1 : 0;
        }

        Assert.Equal(1, won);
    }

    [Fact]
    public async Task Each_job_has_its_own_lease()
    {
        var a = Replica("a");
        var b = Replica("b");

        Assert.True(await a.TryClaimAsync("one", Hour, CancellationToken.None));
        Assert.True(await b.TryClaimAsync("two", Hour, CancellationToken.None));
    }
}
