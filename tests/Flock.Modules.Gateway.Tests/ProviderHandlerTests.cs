using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Gateway.Integration;
using Flock.Modules.Gateway.Services;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flock.Modules.Gateway.Tests;

/// <summary>What Intake can ask the gate's providers, through the mediator.</summary>
public sealed class ProviderHandlerTests
{
    private const string Hash = "sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA==";

    private static GatewayService Gateway(FakeProvider provider) =>
        new GatewayService([provider], null!, null!, new GatewayMetrics(), NullLogger<GatewayService>.Instance);

    [Fact]
    public async Task A_lockfile_is_read_by_the_ecosystems_provider()
    {
        var provider = new FakeProvider { Lockfile = new([new LockedPackage("left-pad", "1.3.0", Integrity.Parse(Hash), true, false)], ["x is a git dependency"]) };

        var result = await new ReadLockfileHandler(Gateway(provider)).HandleAsync(new ReadLockfile("NPM", "{}"), CancellationToken.None);

        var package = Assert.Single(result.Value!.Packages);
        Assert.Equal(new LockedVersion("left-pad", "1.3.0", Hash, true, false), package);
        Assert.Equal(["x is a git dependency"], result.Value.Skipped);
    }

    [Fact]
    public async Task An_unreadable_lockfile_is_an_expected_error()
    {
        var provider = new FakeProvider { LockfileError = new InvalidLockfileException("upload package-lock.json") };

        var result = await new ReadLockfileHandler(Gateway(provider)).HandleAsync(new ReadLockfile("npm", "nope"), CancellationToken.None);

        Assert.Equal(GatewayErrors.InvalidLockfile, result.Error!.Code);
        Assert.Equal("upload package-lock.json", result.Error.Message);
    }

    [Fact]
    public async Task An_ecosystem_without_a_provider_is_an_expected_error()
    {
        var result = await new ReadLockfileHandler(Gateway(new FakeProvider())).HandleAsync(new ReadLockfile("cargo", "{}"), CancellationToken.None);
        var hashes = await new GetUpstreamIntegritiesHandler(Gateway(new FakeProvider())).HandleAsync(new GetUpstreamIntegrities("cargo", "x", ["1"]), CancellationToken.None);

        Assert.Equal(GatewayErrors.UnknownEcosystem, result.Error!.Code);
        Assert.Equal(GatewayErrors.UnknownEcosystem, hashes.Error!.Code);
    }

    [Fact]
    public async Task Upstream_hashes_come_back_in_integrity_form()
    {
        var provider = new FakeProvider { Hashes = new Dictionary<string, Integrity?> { ["1.3.0"] = Integrity.Parse(Hash), ["9.9.9"] = null } };

        var result = await new GetUpstreamIntegritiesHandler(Gateway(provider)).HandleAsync(new GetUpstreamIntegrities("npm", "left-pad", ["1.3.0", "9.9.9"]), CancellationToken.None);

        Assert.Equal(Hash, result.Value!["1.3.0"]);
        Assert.Null(result.Value["9.9.9"]);
    }

    [Fact]
    public async Task Versions_are_described_and_a_provider_that_knows_only_hashes_still_answers()
    {
        var provider = new FakeProvider { Hashes = new Dictionary<string, Integrity?> { ["1.3.0"] = Integrity.Parse(Hash), ["9.9.9"] = null } };

        var result = await new DescribeUpstreamVersionsHandler(Gateway(provider)).HandleAsync(new DescribeUpstreamVersions("npm", "left-pad", ["1.3.0", "9.9.9"]), CancellationToken.None);

        var described = result.Value!["1.3.0"]!;
        Assert.Equal(Hash, described.Integrity);
        Assert.Null(described.Publisher);
        Assert.Empty(described.InstallScripts);
        Assert.Null(result.Value["9.9.9"]);
    }

    [Theory]
    [InlineData(UpstreamFailure.Unavailable)]
    [InlineData(UpstreamFailure.Invalid)]
    public async Task Describing_versions_never_turns_an_upstream_failure_into_a_pass(UpstreamFailure failure)
    {
        var provider = new FakeProvider { HashError = new UpstreamException(failure, "down") };

        var result = await new DescribeUpstreamVersionsHandler(Gateway(provider)).HandleAsync(new DescribeUpstreamVersions("npm", "left-pad", ["1.3.0"]), CancellationToken.None);

        Assert.Equal(GatewayErrors.UpstreamUnavailable, result.Error!.Code);
    }

    [Fact]
    public async Task A_package_upstream_does_not_know_has_no_hashes()
    {
        var provider = new FakeProvider { HashError = new UpstreamException(UpstreamFailure.NotFound, "gone") };

        var result = await new GetUpstreamIntegritiesHandler(Gateway(provider)).HandleAsync(new GetUpstreamIntegrities("npm", "gone", ["1.0.0"]), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value!["1.0.0"]);
    }

    [Theory]
    [InlineData(UpstreamFailure.Unavailable)]
    [InlineData(UpstreamFailure.Invalid)]
    public async Task An_upstream_failure_is_an_error_never_a_pass(UpstreamFailure failure)
    {
        var provider = new FakeProvider { HashError = new UpstreamException(failure, "down") };

        var result = await new GetUpstreamIntegritiesHandler(Gateway(provider)).HandleAsync(new GetUpstreamIntegrities("npm", "left-pad", ["1.3.0"]), CancellationToken.None);

        Assert.Equal(GatewayErrors.UpstreamUnavailable, result.Error!.Code);
    }

    [Fact]
    public async Task The_ecosystems_are_the_providers()
    {
        var ecosystems = await new GetEcosystemsHandler([new FakeProvider()]).HandleAsync(new GetEcosystems(), CancellationToken.None);

        Assert.Equal(["npm"], ecosystems);
    }

    private sealed class FakeProvider : IEcosystemProvider
    {
        public Lockfile Lockfile { get; init; } = new([], []);

        public InvalidLockfileException? LockfileError { get; init; }

        public IReadOnlyDictionary<string, Integrity?> Hashes { get; init; } = new Dictionary<string, Integrity?>();

        public UpstreamException? HashError { get; init; }

        public string Ecosystem => "npm";

        public PackageRequest Parse(string path) => throw new NotSupportedException();

        public Task<ProviderMetadata> GetMetadataAsync(MetadataRequest request, IReadOnlyCollection<ApprovedVersion> approved, GatewayContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<UpstreamArtifact> OpenArtifactAsync(ArtifactRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Lockfile ReadLockfile(string content) => LockfileError is null ? Lockfile : throw LockfileError;

        public Task<IReadOnlyDictionary<string, Integrity?>> GetUpstreamIntegritiesAsync(string name, IReadOnlyCollection<string> versions, CancellationToken cancellationToken) =>
            HashError is null ? Task.FromResult(Hashes) : Task.FromException<IReadOnlyDictionary<string, Integrity?>>(HashError);
    }
}
