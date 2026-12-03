using Flock.Providers.Maven;
using Flock.Providers.Npm;
using Flock.Providers.NuGet;
using Flock.Providers.Oci;
using Flock.Providers.PyPI;
using Flock.Providers.Sdk;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Maintenance;

/// <summary>
/// One real, published version per ecosystem that the nightly run takes through its provider against the
/// live registry. Each is the version flock's recorded fixtures hold, so the same checks run offline in the
/// test suite. A published version never changes, so <see cref="Pinned"/> is what flock would have approved.
/// </summary>
/// <param name="Ecosystem">The provider's ecosystem, as <see cref="IEcosystemProvider.Ecosystem"/> names it.</param>
/// <param name="Name">The package, as flock names it.</param>
/// <param name="Version">The version (for OCI, the image digest).</param>
/// <param name="Artifact">The file the download check takes through the gate's verification.</param>
/// <param name="Pinned">The hash flock approves this version at.</param>
/// <param name="Register">Registers only this ecosystem's provider.</param>
public sealed record Canary(
    string Ecosystem,
    string Name,
    string Version,
    string Artifact,
    Integrity Pinned,
    Action<IServiceCollection, IConfiguration> Register)
{
    /// <summary>For content-addressed ecosystems, the gate path the download check asks for instead of <see cref="Artifact"/>.</summary>
    public string? ContentPath { get; init; }

    /// <summary>The Accept header a client sends for metadata, where the provider answers differently by it.</summary>
    public string? Accept { get; init; }
}

public static class Canaries
{
    private const string HelloWorldIndex = "sha256:1e4c05b897a751332ce85c7e9449da2d93514ea2dea6dbb0e2753c9e949b2bfa";

    public static readonly IReadOnlyList<Canary> All =
    [
        new("npm", "left-pad", "1.3.0", "left-pad-1.3.0.tgz",
            Integrity.Parse("sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA=="),
            (s, c) => s.AddNpmProvider(c)),
        new("pypi", "six", "1.17.0", "six-1.17.0-py2.py3-none-any.whl",
            Integrity.Parse("sha256-CvKhDKVgLqofmvzDzlGy1E0ya/IoXg8ppZ6IcRT3Etk="),
            (s, c) => s.AddPyPIProvider(c))
        {
            Accept = "application/vnd.pypi.simple.v1+json",
        },
        new("nuget", "microsoft.bcl.hashcode", "6.0.0", "microsoft.bcl.hashcode.6.0.0.nupkg",
            Integrity.Parse("sha512-k0mXL9QMC7IN4nRuAHuLWykH8H/ng04IWmGSj72aqlaHztvyA6NNc90Nipuavy1iqByVwiJVoIDkNH/IlcnfLQ=="),
            (s, c) => s.AddNuGetProvider(c)),
        new("maven", "org.slf4j/slf4j-api", "2.0.9", "slf4j-api-2.0.9.jar",
            Integrity.Parse("sha256-//0WR1CTiVahe3o0X3Vxsnf/SjKuJqRf/y45h5zFkfM="),
            (s, c) => s.AddMavenProvider(c)),
        new("oci", "docker.io/library/hello-world", HelloWorldIndex, HelloWorldIndex,
            Integrity.Parse("sha256-HkwFuJenUTMs6Fx+lEnaLZNRTqLeptuw4nU8npSbK/o="),
            (s, c) => s.AddOciProvider(c))
        {
            ContentPath = $"docker.io/library/hello-world/manifests/{HelloWorldIndex}",
        },
    ];

    /// <summary>The canaries for one ecosystem, or all of them when <paramref name="ecosystem"/> is null.</summary>
    public static IReadOnlyList<Canary> Only(string? ecosystem)
    {
        if (ecosystem is null)
        {
            return All;
        }

        var found = All.Where(c => string.Equals(c.Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count > 0
            ? found
            : throw new ArgumentException($"No provider for ecosystem '{ecosystem}'. Known: {string.Join(", ", All.Select(c => c.Ecosystem))}.", nameof(ecosystem));
    }
}
