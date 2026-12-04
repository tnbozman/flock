using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Gateway.Services;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using CatalogueApproved = Flock.Modules.Catalogue.Contracts.ApprovedVersion;
using SdkApproved = Flock.Providers.Sdk.ApprovedVersion;

namespace Flock.Modules.Gateway.Tests;

/// <summary>Sprint 6: the nightly head count looks for every approved version upstream; lost sheep leave the flock.</summary>
public sealed class HeadCountTests
{
    private const string Hash = "sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA==";
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 2, 0, 0, TimeSpan.Zero));
    private readonly List<object> _published = [];

    private Sender? _sender;

    private HeadCountService Service(CountingProvider provider, params PackageKey[] flock)
    {
        var sender = _sender = new Sender(flock);
        return new HeadCountService([provider], sender, new Events(_published),
            Options.Create(new HeadCountOptions()), _clock, NullLogger<HeadCountService>.Instance);
    }

    private static PackageKey Npm(string name, string version) => new("npm", name, version);

    [Fact]
    public async Task A_version_upstream_no_longer_lists_is_a_lost_sheep_noticed_by_the_head_count()
    {
        var provider = new CountingProvider { Missing = { ["left-pad"] = ["1.1.0"] } };

        var result = await Service(provider, Npm("left-pad", "1.1.0"), Npm("left-pad", "1.3.0"), Npm("is-even", "1.0.0")).CountAsync(HeadCountService.Nightly, CancellationToken.None);

        Assert.Equal(3, result.Checked);
        Assert.Equal(["pkg:npm/left-pad@1.1.0"], result.Lost);
        Assert.Null(result.Halted);
        var missing = Assert.Single(_published.OfType<UpstreamMissing>());
        Assert.Equal(("pkg:npm/left-pad@1.1.0", HeadCountService.Nightly), (missing.Purl, missing.NoticedBy));
        Assert.Equal(1, Assert.Single(_published.OfType<FlockCounted>()).Lost);
        Assert.Equal(["is-even", "left-pad"], provider.Asked.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_package_deleted_upstream_loses_every_approved_version()
    {
        var provider = new CountingProvider { Failures = { ["gone"] = UpstreamFailure.NotFound } };

        var result = await Service(provider, Npm("gone", "1.0.0"), Npm("gone", "2.0.0"), Npm("a", "1"), Npm("b", "1"), Npm("c", "1"), Npm("d", "1"), Npm("e", "1"), Npm("f", "1")).CountAsync("Cy", CancellationToken.None);

        Assert.Equal(["pkg:npm/gone@1.0.0", "pkg:npm/gone@2.0.0"], result.Lost);
        Assert.All(_published.OfType<UpstreamMissing>(), m => Assert.Equal("a head count by Cy", m.NoticedBy));
    }

    [Fact]
    public async Task Upstream_that_can_not_answer_changes_nothing()
    {
        var provider = new CountingProvider { Failures = { ["left-pad"] = UpstreamFailure.Unavailable } };

        var result = await Service(provider, Npm("left-pad", "1.3.0")).CountAsync(HeadCountService.Nightly, CancellationToken.None);

        Assert.Empty(result.Lost);
        Assert.Equal(["pkg:npm/left-pad"], result.Unreachable);
        Assert.Empty(_published.OfType<UpstreamMissing>());
    }

    [Fact]
    public async Task When_much_of_the_flock_seems_gone_at_once_nothing_is_marked_lost()
    {
        var provider = new CountingProvider();
        foreach (var name in new[] { "a", "b", "c", "d", "e" })
        {
            provider.Failures[name] = UpstreamFailure.NotFound;
        }

        var result = await Service(provider, Npm("a", "1"), Npm("b", "1"), Npm("c", "1"), Npm("d", "1"), Npm("e", "1"), Npm("f", "1")).CountAsync(HeadCountService.Nightly, CancellationToken.None);

        Assert.NotNull(result.Halted);
        Assert.Empty(_published.OfType<UpstreamMissing>());
        Assert.Equal(0, Assert.Single(_published.OfType<FlockCounted>()).Lost);
    }

    [Fact]
    public async Task A_changed_upstream_hash_is_reported()
    {
        var provider = new CountingProvider { Mismatched = { ["left-pad"] = ["1.3.0"] } };

        var result = await Service(provider, Npm("left-pad", "1.3.0")).CountAsync(HeadCountService.Nightly, CancellationToken.None);

        Assert.Equal(["pkg:npm/left-pad@1.3.0"], result.Changed);
        Assert.Equal("head-count", Assert.Single(_published.OfType<IntegrityMismatch>()).Where);
    }

    [Fact]
    public async Task Versions_upstream_deprecates_are_recorded_for_the_packages_that_answered()
    {
        var provider = new CountingProvider
        {
            Deprecated = { ["left-pad"] = new Dictionary<string, string> { ["1.3.0"] = "use String.prototype.padStart()" } },
            Failures = { ["is-odd"] = UpstreamFailure.Unavailable },
        };

        var result = await Service(provider, Npm("left-pad", "1.3.0"), Npm("is-even", "1.0.0"), Npm("is-odd", "1.0.0")).CountAsync(HeadCountService.Nightly, CancellationToken.None);

        Assert.Equal(["pkg:npm/left-pad@1.3.0"], result.Deprecated);
        var recorded = _sender!.Deprecations!;
        Assert.Equal(["is-even", "left-pad"], recorded.Checked.Select(c => c.Name).Order(StringComparer.Ordinal));
        var deprecated = Assert.Single(recorded.Deprecated);
        Assert.Equal((Npm("left-pad", "1.3.0"), "use String.prototype.padStart()"), (deprecated.Package, deprecated.Message));
    }

    [Theory]
    [InlineData("2026-12-03T01:00:00Z", 1)]
    [InlineData("2026-12-03T02:00:00Z", 24)]
    [InlineData("2026-12-03T23:00:00Z", 3)]
    public void The_nightly_run_is_next_at_two_in_the_morning_utc(string now, int hours)
    {
        Assert.Equal(TimeSpan.FromHours(hours), HeadCountWorker.UntilNext(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromHours(2)));
    }

    private sealed class Sender(PackageKey[] flock) : ISender
    {
        public Dictionary<string, string> Saved { get; } = [];

        public RecordDeprecations? Deprecations { get; private set; }

        private int Record(RecordDeprecations record)
        {
            Deprecations = record;
            return record.Deprecated.Count;
        }

        public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) => request switch
        {
            ListApprovedPackages => Task.FromResult((TResponse)(object)(IReadOnlyList<PackageKey>)flock),
            GetApprovedVersions get => Task.FromResult((TResponse)(object)(IReadOnlyList<CatalogueApproved>)[.. flock
                .Where(p => p.Name == get.Name)
                .Select(p => new CatalogueApproved(p.Version, Hash))]),
            SaveJobResult save => Task.FromResult((TResponse)(object)Saved.TryAdd(save.Job, save.Result)),
            GetJobResult get => Task.FromResult((TResponse)(object?)Saved.GetValueOrDefault(get.Job)!),
            RecordDeprecations record => Task.FromResult((TResponse)(object)Record(record)),
            _ => throw new NotSupportedException(request.GetType().Name),
        };
    }

    private sealed class Events(List<object> published) : IEventPublisher
    {
        public Task PublishAsync<TEvent>(string source, TEvent data, CancellationToken cancellationToken = default)
            where TEvent : IIntegrationEvent
        {
            lock (published)
            {
                published.Add(data);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class CountingProvider : IEcosystemProvider
    {
        public Dictionary<string, string[]> Missing { get; } = [];

        public Dictionary<string, string[]> Mismatched { get; } = [];

        public Dictionary<string, UpstreamFailure> Failures { get; } = [];

        public Dictionary<string, Dictionary<string, string>> Deprecated { get; } = [];

        public List<string> Asked { get; } = [];

        public string Ecosystem => "npm";

        public PackageRequest Parse(string path) => throw new NotSupportedException();

        public Task<ProviderMetadata> GetMetadataAsync(MetadataRequest request, IReadOnlyCollection<SdkApproved> approved, GatewayContext context, CancellationToken cancellationToken)
        {
            lock (Asked)
            {
                Asked.Add(request.Name);
            }

            return Failures.TryGetValue(request.Name, out var failure)
                ? Task.FromException<ProviderMetadata>(new UpstreamException(failure, "upstream"))
                : Task.FromResult(new ProviderMetadata([], "application/json", Missing.GetValueOrDefault(request.Name, []), Mismatched.GetValueOrDefault(request.Name, []))
                {
                    Deprecated = Deprecated.GetValueOrDefault(request.Name) ?? new Dictionary<string, string>(),
                });
        }

        public Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Lockfile ReadLockfile(string content) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, Integrity?>> GetUpstreamIntegritiesAsync(string name, IReadOnlyCollection<string> versions, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
