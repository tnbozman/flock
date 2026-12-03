using System.Globalization;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;

namespace Flock.Providers.Npm;

/// <summary>Reads the vet check's evidence for npm versions out of a full packument.</summary>
internal static class NpmVersionFacts
{
    /// <summary>The lifecycle scripts npm runs on install. <c>prepare</c> runs only for git dependencies, which flock doesn't serve.</summary>
    private static readonly string[] InstallLifecycle = ["preinstall", "install", "postinstall"];

    public static IReadOnlyDictionary<string, VersionFacts?> Describe(string name, JsonObject packument, IReadOnlyCollection<string> versions)
    {
        var upstream = packument["versions"] as JsonObject
            ?? throw new UpstreamException(UpstreamFailure.Invalid, $"The npm registry's answer for {name} has no versions.");
        var ordered = upstream
            .Select(v => (Version: v.Key, Parsed: SemanticVersion.TryParse(v.Key)))
            .Where(v => v.Parsed is not null)
            .OrderBy(v => v.Parsed)
            .ToList();
        var resembles = NpmPopularPackages.Resembles(name);

        var facts = new Dictionary<string, VersionFacts?>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            if (upstream[version] is not JsonObject document
                || document["dist"]?["integrity"] is not JsonValue integrity
                || !integrity.TryGetValue<string>(out var sri)
                || Integrity.Strongest(sri) is not { } hash)
            {
                facts[version] = null;
                continue;
            }

            var index = ordered.FindIndex(v => v.Version == version);
            var previous = index > 0 ? ordered[index - 1].Version : null;
            facts[version] = new VersionFacts(hash)
            {
                Publisher = Publisher(document),
                PreviousVersion = previous,
                PreviousPublisher = previous is null ? null : Publisher(upstream[previous] as JsonObject),
                PublishedAt = PublishedAt(packument, version),
                InstallScripts = InstallScripts(document),
                HasProvenance = document["dist"]?["attestations"]?["provenance"] is JsonObject,
                ResemblesPopular = resembles,
            };
        }

        return facts;
    }

    private static string? Publisher(JsonObject? document) =>
        document?["_npmUser"]?["name"] is JsonValue user && user.TryGetValue<string>(out var value) ? value : null;

    private static DateTimeOffset? PublishedAt(JsonObject packument, string version) =>
        packument["time"]?[version] is JsonValue time && time.TryGetValue<string>(out var value)
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at
            : null;

    private static List<string> InstallScripts(JsonObject document)
    {
        var scripts = document["scripts"] as JsonObject;
        var found = new List<string>();
        foreach (var lifecycle in InstallLifecycle)
        {
            if (scripts?[lifecycle] is JsonValue script && script.TryGetValue<string>(out var command))
            {
                found.Add($"{lifecycle}: {command}");
            }
        }

        // A binding.gyp makes npm run node-gyp rebuild even with no install script listed.
        if (found.Count == 0 && document["gypfile"] is JsonValue gyp && gyp.TryGetValue<bool>(out var hasGyp) && hasGyp)
        {
            found.Add("install: node-gyp rebuild (binding.gyp)");
        }

        return found;
    }
}
