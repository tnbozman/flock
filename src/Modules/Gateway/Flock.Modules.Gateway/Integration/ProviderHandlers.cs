using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Results;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Gateway.Services;
using Flock.Providers.Sdk;

namespace Flock.Modules.Gateway.Integration;

/// <summary>Reads a lockfile with the ecosystem's provider, for Intake.</summary>
internal sealed class ReadLockfileHandler(IGatewayService gateway) : IRequestHandler<ReadLockfile, Result<LockfileTree>>
{
    public Task<Result<LockfileTree>> HandleAsync(ReadLockfile request, CancellationToken cancellationToken)
    {
        if (gateway.FindProvider(request.Ecosystem) is not { } provider)
        {
            return Task.FromResult<Result<LockfileTree>>(Errors.Unknown(request.Ecosystem));
        }

        try
        {
            var lockfile = provider.ReadLockfile(request.Content);
            var tree = new LockfileTree(
                [.. lockfile.Packages.Select(p => new LockedVersion(p.Name, p.Version, p.Integrity?.ToString(), p.Direct, p.Development))],
                lockfile.Skipped);
            return Task.FromResult<Result<LockfileTree>>(tree);
        }
        catch (InvalidLockfileException ex)
        {
            return Task.FromResult<Result<LockfileTree>>(new Error(GatewayErrors.InvalidLockfile, ex.Message));
        }
    }
}

/// <summary>Asks upstream for published hashes, for Intake. Upstream failures are errors, never a pass.</summary>
internal sealed class GetUpstreamIntegritiesHandler(IGatewayService gateway)
    : IRequestHandler<GetUpstreamIntegrities, Result<IReadOnlyDictionary<string, string?>>>
{
    public async Task<Result<IReadOnlyDictionary<string, string?>>> HandleAsync(GetUpstreamIntegrities request, CancellationToken cancellationToken)
    {
        if (gateway.FindProvider(request.Ecosystem) is not { } provider)
        {
            return Errors.Unknown(request.Ecosystem);
        }

        try
        {
            var hashes = await provider.GetUpstreamIntegritiesAsync(request.Name, request.Versions, cancellationToken);
            return hashes.ToDictionary(h => h.Key, h => h.Value?.ToString(), StringComparer.Ordinal);
        }
        catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.NotFound)
        {
            return request.Versions.Distinct(StringComparer.Ordinal).ToDictionary(v => v, _ => (string?)null, StringComparer.Ordinal);
        }
        catch (UpstreamException ex)
        {
            return new Error(GatewayErrors.UpstreamUnavailable, $"The upstream {provider.Ecosystem} registry didn't give a usable answer for {request.Name}: {ex.Message}");
        }
    }
}

/// <summary>Describes upstream versions for Intake's vet check. Upstream failures are errors, never a pass.</summary>
internal sealed class DescribeUpstreamVersionsHandler(IGatewayService gateway)
    : IRequestHandler<DescribeUpstreamVersions, Result<IReadOnlyDictionary<string, UpstreamVersion?>>>
{
    public async Task<Result<IReadOnlyDictionary<string, UpstreamVersion?>>> HandleAsync(DescribeUpstreamVersions request, CancellationToken cancellationToken)
    {
        if (gateway.FindProvider(request.Ecosystem) is not { } provider)
        {
            return Errors.Unknown(request.Ecosystem);
        }

        try
        {
            var facts = await provider.DescribeVersionsAsync(request.Name, request.Versions, cancellationToken);
            return facts.ToDictionary(f => f.Key, f => f.Value is { } v ? ToContract(v) : null, StringComparer.Ordinal);
        }
        catch (UpstreamException ex) when (ex.Failure == UpstreamFailure.NotFound)
        {
            return request.Versions.Distinct(StringComparer.Ordinal).ToDictionary(v => v, _ => (UpstreamVersion?)null, StringComparer.Ordinal);
        }
        catch (UpstreamException ex)
        {
            return new Error(GatewayErrors.UpstreamUnavailable, $"The upstream {provider.Ecosystem} registry didn't give a usable answer for {request.Name}: {ex.Message}");
        }
    }

    private static UpstreamVersion ToContract(VersionFacts v) =>
        new(v.Integrity.ToString(), v.Publisher, v.PreviousVersion, v.PreviousPublisher, v.PublisherChanged, v.PublishedAt, v.InstallScripts, v.HasProvenance, v.ResemblesPopular, v.Files?.Text);
}

/// <summary>Compares two versions' contents, for the Agents module's MCP tool and anyone else who asks.</summary>
internal sealed class CompareVersionsHandler(IComparisonService comparisons) : IRequestHandler<CompareVersions, Result<VersionComparison>>
{
    public Task<Result<VersionComparison>> HandleAsync(CompareVersions request, CancellationToken cancellationToken) =>
        comparisons.CompareAsync(request, cancellationToken);
}

/// <summary>Lists the ecosystems the gate serves.</summary>
internal sealed class GetEcosystemsHandler(IEnumerable<IEcosystemProvider> providers) : IRequestHandler<GetEcosystems, IReadOnlyList<string>>
{
    public Task<IReadOnlyList<string>> HandleAsync(GetEcosystems request, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([.. providers.Select(p => p.Ecosystem).Order(StringComparer.Ordinal)]);
}

internal static class Errors
{
    public static Error Unknown(string ecosystem) =>
        new(GatewayErrors.UnknownEcosystem, $"flock has no provider for '{ecosystem}'.");
}
