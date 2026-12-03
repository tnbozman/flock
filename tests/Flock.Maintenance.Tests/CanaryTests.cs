using Flock.Host;
using Flock.Providers.Sdk;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Maintenance.Tests;

/// <summary>
/// The provider registry: every ecosystem the host serves has a canary (a real, published, immutable
/// version) that the nightly run installs through that provider against the live registry.
/// </summary>
public sealed class CanaryTests
{
    [Fact]
    public void Every_provider_the_host_serves_has_a_canary()
    {
        var services = new ServiceCollection();
        ProviderCatalog.Register(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        var served = services.BuildServiceProvider().GetServices<IEcosystemProvider>().Select(p => p.Ecosystem).Order(StringComparer.Ordinal);

        Assert.Equal(served, Canaries.All.Select(c => c.Ecosystem).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_provider_has_a_row_in_the_provider_registry()
    {
        var registry = File.ReadAllText(Path.Combine(Repository.Root, "docs", "providers.md"));

        Assert.All(Canaries.All, c => Assert.Contains($"`{c.Ecosystem}`", registry, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_canary_passes_its_contract_against_the_recorded_registry()
    {
        var results = await new UpstreamChecks(Recorded.For).RunAsync(Canaries.All, drill: null, CancellationToken.None);

        Assert.All(results, r => Assert.True(r.Severity == Severity.Pass, $"{r.Ecosystem} {r.Check}: {r.Detail}"));
        Assert.Equal(Canaries.All.Count * 3, results.Count);
    }

    [Fact]
    public async Task One_ecosystem_can_be_checked_on_its_own()
    {
        var results = await new UpstreamChecks(Recorded.For).RunAsync(Canaries.Only("npm"), drill: null, CancellationToken.None);

        Assert.All(results, r => Assert.Equal("npm", r.Ecosystem));
        Assert.Equal(["describe", "metadata", "download"], results.Select(r => r.Check));
    }
}

internal static class Repository
{
    public static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Flock.slnx")))
            {
                dir = dir.Parent;
            }

            return dir?.FullName ?? throw new InvalidOperationException("Flock.slnx not found above the test output.");
        }
    }
}
