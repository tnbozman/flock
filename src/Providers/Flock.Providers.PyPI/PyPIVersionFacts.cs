using Flock.Providers.Sdk;

namespace Flock.Providers.PyPI;

/// <summary>Reads the vet check's evidence for PyPI releases from a project page.</summary>
internal static class PyPIVersionFacts
{
    /// <summary>What pip runs when a release has no wheel: it builds the sdist, running its build code.</summary>
    public const string BuildFromSource = "setup: builds from source (no wheel), running the package's build code";

    /// <summary>
    /// Describes each version. A version upstream doesn't have, or has yanked (every file withdrawn,
    /// PEP 592), maps to null: it can't join the flock.
    /// </summary>
    public static IReadOnlyDictionary<string, VersionFacts?> Describe(PyPIProject project, IReadOnlyCollection<string> versions)
    {
        var ordered = project.Versions
            .Select(v => (Text: v, Parsed: Pep440Version.TryParse(v)))
            .Where(v => v.Parsed is not null && project.Release(v.Text) is not null)
            .OrderBy(v => v.Parsed)
            .ToList();
        var resembles = PyPIPopularPackages.Resembles(project.Name);
        var facts = new Dictionary<string, VersionFacts?>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            var release = project.Release(version);
            if (release is null || PyPIProject.IsYanked(release))
            {
                facts[version] = null;
                continue;
            }

            var parsed = Pep440Version.TryParse(version);
            var previous = parsed is null ? null : ordered.LastOrDefault(v => v.Parsed!.CompareTo(parsed) < 0).Text;
            facts[version] = new VersionFacts(PyPIProject.Digest(release.Select(f => f.Sha256)))
            {
                PreviousVersion = previous,
                PublishedAt = release.Min(f => f.UploadedAt),
                InstallScripts = release.Any(f => f.IsWheel) ? [] : [BuildFromSource],
                HasProvenance = release.Any(f => f.HasProvenance),
                ResemblesPopular = resembles,
            };
        }

        return facts;
    }
}
