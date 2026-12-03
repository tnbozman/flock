using System.Text.RegularExpressions;
using Flock.Providers.Sdk;

namespace Flock.Providers.Oci;

/// <summary>
/// The OCI "lockfile": any text that pins images by digest, such as a Dockerfile's <c>FROM</c> lines,
/// a compose file, Kubernetes manifests or a plain list. Every <c>name[:tag]@sha256:...</c> in it is a
/// version to request. Images named only by tag are skipped and said so: a tag can move, so flock
/// approves digests.
/// </summary>
internal static partial class ImageListReader
{
    // A reference pinned by digest: [registry/]repository[:tag]@digest.
    [GeneratedRegex(@"(?<![A-Za-z0-9._/:@-])(?<name>[A-Za-z0-9][A-Za-z0-9._-]*(?::[0-9]+(?=/))?(?:/[A-Za-z0-9._-]+)*)(?::(?<tag>[A-Za-z0-9_][A-Za-z0-9._-]{0,127}))?@(?<digest>sha256:[a-f0-9]{64}|sha512:[a-f0-9]{128})", RegexOptions.CultureInvariant)]
    private static partial Regex Pinned();

    // Where an image is named by tag only: a Dockerfile FROM, or an image: key in YAML.
    [GeneratedRegex(@"^\s*(?:-\s*)?(?:FROM(?:\s+--platform=\S+)?\s+|image:\s*[""']?)(?<ref>[A-Za-z0-9][^\s""'@]*)[""']?\s*(?:AS\s+\S+\s*)?$", RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    // A Dockerfile stage's name, which later FROM lines may use instead of an image.
    [GeneratedRegex(@"^\s*FROM\s+.+\s+AS\s+(?<stage>\S+)\s*$", RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Stage();

    public static Lockfile Read(string content, IReadOnlyDictionary<string, OciRegistry> registries)
    {
        var packages = new Dictionary<(string, string), LockedPackage>();
        var skipped = new List<string>();
        foreach (Match match in Pinned().Matches(content))
        {
            var written = match.Groups["name"].Value;
            var digest = match.Groups["digest"].Value;
            var name = Qualify(written, registries);
            if (name is null)
            {
                Skip(skipped, $"{written}@{digest}: flock doesn't read from its registry. Add it under Providers:oci:Registries, or use an image from {string.Join(", ", registries.Keys.Order(StringComparer.Ordinal))}.");
                continue;
            }

            packages.TryAdd((name, digest), new LockedPackage(name, digest, OciNames.Integrity(digest), Direct: true, Development: false));
        }

        var stages = Stage().Matches(content).Select(m => m.Groups["stage"].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Named().Matches(content))
        {
            var written = match.Groups["ref"].Value;
            if (written.Contains('$', StringComparison.Ordinal) || string.Equals(written, "scratch", StringComparison.Ordinal) || stages.Contains(written))
            {
                continue;
            }

            Skip(skipped, $"{written} is named by tag, which can move. Pin it by digest (docker buildx imagetools inspect {written}) and ask for that.");
        }

        if (packages.Count == 0 && skipped.Count == 0)
        {
            throw new InvalidLockfileException(
                "No images pinned by digest were found. Paste a Dockerfile, a compose file, Kubernetes manifests or a list of images, each written as name@sha256:...");
        }

        return new Lockfile([.. packages.Values.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Version, StringComparer.Ordinal)], skipped);
    }

    /// <summary>The name in flock's form (registry first, lower case), or null when flock doesn't read from its registry.</summary>
    internal static string? Qualify(string written, IReadOnlyDictionary<string, OciRegistry> registries)
    {
        var name = written.ToLowerInvariant();
        var slash = name.IndexOf('/', StringComparison.Ordinal);
        var first = slash < 0 ? null : name[..slash];

        // As the Docker CLI reads names: a first part with a dot, a port or "localhost" is a registry.
        var hasRegistry = first is not null && (registries.ContainsKey(first) || first.Contains('.', StringComparison.Ordinal) || first.Contains(':', StringComparison.Ordinal) || first == "localhost");
        if (first == "index.docker.io" || first == "registry-1.docker.io")
        {
            name = "docker.io" + name[slash..];
        }
        else if (!hasRegistry)
        {
            name = "docker.io/" + name;
        }

        return OciNames.TryParse(name, registries, out var image) ? image.ToString() : null;
    }

    private static void Skip(List<string> skipped, string reason)
    {
        if (!skipped.Contains(reason, StringComparer.Ordinal))
        {
            skipped.Add(reason);
        }
    }
}
