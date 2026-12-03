using Flock.Providers.Sdk;

namespace Flock.Providers.Maven;

/// <summary>
/// Reads the gate's Maven paths, which follow the Maven 2 repository layout so mvn and Gradle use the gate
/// as a plain repository: <c>{group path}/{artifact}/maven-metadata.xml</c> (the version list) and
/// <c>{group path}/{artifact}/{version}/{file}</c> (one file of a version).
/// </summary>
internal static class MavenRequestParser
{
    public const string Metadata = "maven-metadata.xml";

    /// <summary>Checksum files the gate writes itself, from the hashes flock recorded at approval.</summary>
    public static readonly string[] ServedChecksums = ["sha1", "sha256"];

    /// <summary>Signature and checksum files the gate doesn't serve. Clients treat them as absent.</summary>
    private static readonly string[] Unserved = [".md5", ".sha512", ".asc", ".sigstore.json", ".sigstore"];

    public static PackageRequest Parse(string path)
    {
        string[] segments;
        try
        {
            segments = [.. path.Trim('/').Split('/').Select(Uri.UnescapeDataString)];
        }
        catch (UriFormatException)
        {
            return new UnsupportedRequest("The path isn't valid.");
        }

        if (segments.Any(s => s.Length == 0 || s is "." or ".."))
        {
            return new UnsupportedRequest("The path isn't a Maven repository path.");
        }

        var file = segments[^1];
        if (Unserved.Any(s => file.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
        {
            return new UnsupportedRequest($"flock doesn't serve {file}: it writes .sha1 and .sha256 checksums from the hashes it recorded at approval, and verifies every file itself.");
        }

        if (file.StartsWith(Metadata, StringComparison.Ordinal))
        {
            return ParseMetadata(segments, file);
        }

        if (segments.Length < 4)
        {
            return new UnsupportedRequest("flock serves Maven repository paths, {group}/{artifact}/{version}/{file} and {group}/{artifact}/maven-metadata.xml, not searches, indexes or uploads.");
        }

        var group = string.Join('.', segments[..^3]);
        var artifact = segments[^3];
        var version = segments[^2];
        if (!MavenCoordinates.IsId(artifact) || segments[..^3].Any(s => !MavenCoordinates.IsId(s)))
        {
            return new UnsupportedRequest($"'{group}:{artifact}' isn't a Maven group and artifact id.");
        }

        if (MavenCoordinates.IsSnapshot(version))
        {
            return new UnsupportedRequest($"{version} is a snapshot. Snapshots change under the same version, so flock only serves releases.");
        }

        var coordinates = new MavenCoordinates(group, artifact);
        if (!MavenCoordinates.IsVersion(version) || !IsFileOf(file, coordinates.Stem(version)))
        {
            return new UnsupportedRequest($"'{file}' isn't a file of {coordinates.Gav(version)}.");
        }

        return new ArtifactRequest(coordinates.Name, version, file);
    }

    /// <summary>Where the gate serves a version's file.</summary>
    public static string FilePath(MavenCoordinates coordinates, string version, string file) =>
        coordinates.VersionDirectory(version) + file;

    /// <summary>Splits a served checksum name, <c>x.jar.sha1</c>, into the file and the algorithm.</summary>
    public static (string File, string? Checksum) SplitChecksum(string file)
    {
        foreach (var algorithm in ServedChecksums)
        {
            if (file.EndsWith("." + algorithm, StringComparison.OrdinalIgnoreCase))
            {
                return (file[..^(algorithm.Length + 1)], algorithm);
            }
        }

        return (file, null);
    }

    private static PackageRequest ParseMetadata(string[] segments, string file)
    {
        var checksum = file == Metadata ? null : ServedChecksums.FirstOrDefault(a => file == $"{Metadata}.{a}");
        if (file != Metadata && checksum is null)
        {
            return new UnsupportedRequest($"flock doesn't serve {file}.");
        }

        if (segments.Length < 3 || segments[..^1].Any(s => !MavenCoordinates.IsId(s)))
        {
            return new UnsupportedRequest("flock serves an artifact's maven-metadata.xml only, at {group}/{artifact}/maven-metadata.xml. Name plugins in full (groupId:artifactId:version:goal) rather than by prefix.");
        }

        var coordinates = new MavenCoordinates(string.Join('.', segments[..^2]), segments[^2]);
        return new MetadataRequest(coordinates.Name) { Checksum = checksum };
    }

    /// <summary>True for <c>{stem}.ext</c> and <c>{stem}-classifier.ext</c>, and their served checksums.</summary>
    private static bool IsFileOf(string file, string stem)
    {
        var (name, _) = SplitChecksum(file);
        if (name.Length <= stem.Length + 1 || !name.StartsWith(stem, StringComparison.Ordinal) || name[stem.Length] is not ('.' or '-'))
        {
            return false;
        }

        return name.Length <= 255 && name.All(c => c > ' ' && c < 127 && c is not ('/' or '\\'));
    }
}
