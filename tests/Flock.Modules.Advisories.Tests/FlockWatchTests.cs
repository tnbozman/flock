using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Integration;
using Flock.Modules.Advisories.Services;
using Flock.Modules.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Advisories.Tests;

/// <summary>Sprint 6: the watch scans the flock on its own every hour, so a new severe advisory quarantines within the hour.</summary>
public sealed class FlockWatchTests
{
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Clock.At();
    private readonly FakeEvents _events = new();
    private readonly ScriptedScans _scans = new();

    private FlockWatch Watch(AdvisoriesOptions? options = null)
    {
        var services = new ServiceCollection().AddScoped<IAdvisoryService>(_ => _scans).AddSingleton<Flock.BuildingBlocks.Events.IEventPublisher>(_events).BuildServiceProvider();
        return new FlockWatch(services.GetRequiredService<IServiceScopeFactory>(), Options.Create(options ?? new AdvisoriesOptions()), _clock, NullLogger<FlockWatch>.Instance);
    }

    [Fact]
    public async Task The_worker_scans_the_flock_as_the_watch_once_an_hour()
    {
        var watch = Watch();
        using var worker = new FlockWatchWorker(watch, Options.Create(new AdvisoriesOptions()), _clock, NullLogger<FlockWatchWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);

        // The worker starts on its own thread, so step the clock a minute at a time and see when each round runs.
        Assert.InRange(await StepUntil(1), 60, 63);
        Assert.InRange(await StepUntil(2), 60, 63);

        await worker.StopAsync(CancellationToken.None);
        Assert.All(_scans.By, by => Assert.Equal(FlockWatch.Watcher, by));
        Assert.Equal(_clock.GetUtcNow(), watch.Status.LastRunAt);
        Assert.Equal(1, watch.Status.LastResult!.Quarantined);
    }

    private async Task<int> StepUntil(int rounds)
    {
        var stepped = 0;
        while (_scans.By.Count < rounds && stepped < 90)
        {
            await Task.Delay(5);
            _clock.Advance(TimeSpan.FromMinutes(1));
            stepped++;
            await _scans.Settle();
        }

        return stepped;
    }

    [Fact]
    public async Task A_failing_feed_is_raised_once_and_cleared_when_it_answers_again()
    {
        var watch = Watch();
        _scans.Fail = true;

        await watch.RunAsync(CancellationToken.None);
        await watch.RunAsync(CancellationToken.None);

        var failed = Assert.Single(_events.Published.OfType<WatchFailed>());
        Assert.Contains("OSV", failed.Reason, StringComparison.Ordinal);
        Assert.NotNull(watch.Status.FailingSince);

        _scans.Fail = false;
        await watch.RunAsync(CancellationToken.None);
        Assert.Null(watch.Status.FailingSince);
        Assert.Null(watch.Status.Failure);
    }

    [Fact]
    public async Task A_watch_that_is_switched_off_never_scans()
    {
        var options = new AdvisoriesOptions { Watch = false };
        using var worker = new FlockWatchWorker(Watch(options), Options.Create(options), _clock, NullLogger<FlockWatchWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);

        _clock.Advance(TimeSpan.FromHours(3));
        await worker.StopAsync(CancellationToken.None);

        Assert.Empty(_scans.By);
    }

    private sealed class ScriptedScans : IAdvisoryService
    {
        private readonly SemaphoreSlim _ran = new(0);

        public List<PersonRef> By { get; } = [];

        public bool Fail { get; set; }

        /// <summary>Gives a round the clock just released a moment to run.</summary>
        public Task<bool> Settle() => _ran.WaitAsync(TimeSpan.FromMilliseconds(15));

        public Task<Result<ScanResult>> ScanAsync(PersonRef by, CancellationToken cancellationToken)
        {
            By.Add(by);
            _ran.Release();
            return Task.FromResult(Fail
                ? new Error(AdvisoryErrors.Unavailable, "OSV didn't give a usable answer.")
                : Result<ScanResult>.Success(new ScanResult(3, [], 1)));
        }

        public Task<Result<IReadOnlyList<VersionAdvisories>>> FindAsync(string ecosystem, IReadOnlyList<AdvisoryQuery> versions, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<VersionAdvisories>> ForPurlAsync(string purl, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
