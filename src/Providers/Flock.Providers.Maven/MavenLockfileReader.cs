using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Flock.Providers.Sdk;

namespace Flock.Providers.Maven;

/// <summary>
/// Reads what a JVM build pins, in any of the forms its tools write. None of them records a hash flock
/// can use for a whole version, so flock hashes every file itself when it describes a version upstream.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Gradle's dependency verification file, <c>gradle/verification-metadata.xml</c>
/// (<c>gradle --write-verification-metadata sha256 build</c>): everything the build downloads, plugins included.</item>
/// <item>A Gradle lockfile, <c>gradle.lockfile</c> (<c>gradle dependencies --write-locks</c>): the resolved dependencies.</item>
/// <item>A Maven inventory: the poms in a fresh local repository after one build against Maven Central
/// (<c>find . -name '*.pom'</c> inside it), which covers plugins and parent poms too.</item>
/// <item>The output of <c>mvn dependency:tree -DoutputFile=…</c>: the dependencies, direct ones marked.</item>
/// </list>
/// </remarks>
internal static partial class MavenLockfileReader
{
    public const string Advice =
        "Upload gradle/verification-metadata.xml (gradle --write-verification-metadata sha256 build), a gradle.lockfile, " +
        "or for Maven the list of poms a build downloaded: mvn -Dmaven.repo.local=.flock-m2 verify, then (cd .flock-m2 && find . -name '*.pom').";

    [GeneratedRegex(@"^(?<group>[A-Za-z0-9_.\-]+):(?<artifact>[A-Za-z0-9_.\-]+):(?<version>[^:=\s]+)=(?<configurations>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex GradleLock();

    [GeneratedRegex(@"^(?<indent>(?:[|+\\ ]  )*)(?:\+-|\\-) (?<coordinates>[^\s]+)(?<rest>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex TreeLine();

    private sealed record Entry(string Name, string Version, bool Direct, bool Development);

    public static Lockfile Read(string content)
    {
        var text = content.TrimStart('﻿').Trim();
        if (text.Length == 0)
        {
            throw new InvalidLockfileException($"The file is empty. {Advice}");
        }

        var skipped = new List<string>();
        var entries = text.StartsWith('<') ? VerificationMetadata(text, skipped) : Lines(text, skipped);
        var packages = entries
            .GroupBy(e => (e.Name, e.Version))
            .Select(g => new LockedPackage(g.Key.Name, g.Key.Version, null, g.Any(e => e.Direct), g.All(e => e.Development)))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Version, MavenVersion.Instance)
            .ToList();
        return new Lockfile(packages, skipped);
    }

    private static List<Entry> VerificationMetadata(string text, List<string> skipped)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new InvalidLockfileException($"That XML can't be read: {ex.Message} {Advice}", ex);
        }

        if (document.Root?.Name.LocalName != "verification-metadata")
        {
            throw new InvalidLockfileException($"That's XML, but not Gradle's verification-metadata.xml. A pom.xml lists ranges and leaves out transitive dependencies, so it isn't a lockfile. {Advice}");
        }

        var entries = new List<Entry>();
        foreach (var component in document.Descendants().Where(e => e.Name.LocalName == "component"))
        {
            Add(entries, skipped, (string?)component.Attribute("group"), (string?)component.Attribute("name"), (string?)component.Attribute("version"), direct: true, development: false);
        }

        return entries;
    }

    private static List<Entry> Lines(string text, List<string> skipped)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n')
            .Select(l => l.StartsWith("[INFO] ", StringComparison.Ordinal) ? l[7..] : l)
            .Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#'))
            .ToList();
        if (lines.Any(l => TreeLine().IsMatch(l)))
        {
            return Tree(lines, skipped);
        }

        if (lines.Any(l => l.TrimEnd().EndsWith(".pom", StringComparison.Ordinal)))
        {
            return Inventory(lines, skipped);
        }

        if (lines.Any(l => GradleLock().IsMatch(l.Trim())))
        {
            return GradleLockfile(lines, skipped);
        }

        throw new InvalidLockfileException($"That isn't a JVM lockfile flock reads. {Advice}");
    }

    private static List<Entry> GradleLockfile(List<string> lines, List<string> skipped)
    {
        var entries = new List<Entry>();
        foreach (var line in lines.Select(l => l.Trim()))
        {
            if (line.StartsWith("empty=", StringComparison.Ordinal))
            {
                continue;
            }

            var match = GradleLock().Match(line);
            if (!match.Success)
            {
                throw new InvalidLockfileException($"'{line}' isn't a gradle.lockfile line (group:artifact:version=configurations). {Advice}");
            }

            // Only test configurations need it: development-only.
            var configurations = match.Groups["configurations"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var development = configurations.Length > 0 && configurations.All(c => c.StartsWith("test", StringComparison.OrdinalIgnoreCase));
            Add(entries, skipped, match.Groups["group"].Value, match.Groups["artifact"].Value, match.Groups["version"].Value, direct: true, development);
        }

        return entries;
    }

    private static List<Entry> Tree(List<string> lines, List<string> skipped)
    {
        var entries = new List<Entry>();
        foreach (var line in lines)
        {
            var match = TreeLine().Match(line);
            if (!match.Success)
            {
                continue; // The project itself, at the root.
            }

            // group:artifact:type[:classifier]:version:scope
            var parts = match.Groups["coordinates"].Value.Split(':');
            if (parts.Length is not (5 or 6))
            {
                skipped.Add($"{match.Groups["coordinates"].Value}: not group:artifact:type:version:scope.");
                continue;
            }

            var depth = match.Groups["indent"].Value.Length / 3;
            Add(entries, skipped, parts[0], parts[1], parts[^2], direct: depth == 0, development: parts[^1] == "test");
        }

        return entries;
    }

    private static List<Entry> Inventory(List<string> lines, List<string> skipped)
    {
        var entries = new List<Entry>();
        foreach (var raw in lines.Select(l => l.Trim().Replace('\\', '/')))
        {
            if (!raw.EndsWith(".pom", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = raw.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
            var cache = parts.IndexOf("files-2.1");
            if (cache >= 0 && parts.Count - cache == 6)
            {
                // Gradle's cache: files-2.1/{group}/{artifact}/{version}/{sha1}/{file}
                Add(entries, skipped, parts[cache + 1], parts[cache + 2], parts[cache + 3], direct: true, development: false);
                continue;
            }

            if (parts.Count < 4 || parts[^1] != $"{parts[^3]}-{parts[^2]}.pom")
            {
                skipped.Add($"{raw}: not a pom in a Maven repository layout.");
                continue;
            }

            Add(entries, skipped, string.Join('.', parts[..^3]), parts[^3], parts[^2], direct: true, development: false);
        }

        return entries;
    }

    private static void Add(List<Entry> entries, List<string> skipped, string? group, string? artifact, string? version, bool direct, bool development)
    {
        var what = $"{group}:{artifact}:{version}";
        if (group is null || artifact is null || version is null || !MavenCoordinates.IsId(group) || !MavenCoordinates.IsId(artifact))
        {
            skipped.Add($"{what}: not a Maven group, artifact and version.");
        }
        else if (MavenCoordinates.IsSnapshot(version))
        {
            skipped.Add($"{what}: a snapshot. flock only brings in releases, which can't change.");
        }
        else if (!MavenCoordinates.IsVersion(version))
        {
            skipped.Add($"{what}: not an exact version.");
        }
        else
        {
            entries.Add(new Entry(new MavenCoordinates(group, artifact).Name, version, direct, development));
        }
    }
}
