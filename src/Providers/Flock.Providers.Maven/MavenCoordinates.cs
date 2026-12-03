using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Flock.Providers.Maven;

/// <summary>
/// A Maven artifact's group and artifact id. flock names it as its package URL does,
/// <c>group/artifact</c> (<c>pkg:maven/org.slf4j/slf4j-api</c>), so the name splits back the same way.
/// </summary>
internal sealed partial record MavenCoordinates(string Group, string Artifact)
{
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Id();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.+\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionText();

    /// <summary>The name flock records: <c>group/artifact</c>.</summary>
    public string Name => $"{Group}/{Artifact}";

    /// <summary>Maven's own spelling: <c>group:artifact</c>.</summary>
    public string Gav(string? version = null) => version is null ? $"{Group}:{Artifact}" : $"{Group}:{Artifact}:{version}";

    /// <summary>Where the repository keeps it: <c>org/slf4j/slf4j-api/</c>.</summary>
    public string Directory => $"{Group.Replace('.', '/')}/{Artifact}/";

    /// <summary>Where the repository keeps one version's files.</summary>
    public string VersionDirectory(string version) => $"{Directory}{version}/";

    /// <summary>The file name every file of a version starts with: <c>slf4j-api-2.0.9</c>.</summary>
    public string Stem(string version) => $"{Artifact}-{version}";

    public override string ToString() => Name;

    public static bool IsId(string text) => text.Length is > 0 and <= 200 && Id().IsMatch(text) && !text.Contains("..", StringComparison.Ordinal);

    /// <summary>A release version flock can serve. Snapshots aren't: they change under the same name.</summary>
    public static bool IsVersion(string text) =>
        text.Length is > 0 and <= 128 && VersionText().IsMatch(text) && !text.Contains("..", StringComparison.Ordinal) && !IsSnapshot(text);

    public static bool IsSnapshot(string version) => version.EndsWith("-SNAPSHOT", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads flock's name, <c>group/artifact</c>, or Maven's, <c>group:artifact</c>.</summary>
    public static bool TryParse(string? name, [NotNullWhen(true)] out MavenCoordinates? coordinates)
    {
        coordinates = null;
        var parts = name?.Split(name.Contains('/', StringComparison.Ordinal) ? '/' : ':');
        if (parts is not [var group, var artifact] || !IsId(group) || !IsId(artifact))
        {
            return false;
        }

        coordinates = new MavenCoordinates(group, artifact);
        return true;
    }
}
