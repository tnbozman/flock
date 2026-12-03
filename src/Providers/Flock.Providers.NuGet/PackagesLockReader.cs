using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;

namespace Flock.Providers.NuGet;

/// <summary>
/// Reads NuGet's <c>packages.lock.json</c> (version 1 or 2): every package each target framework
/// resolves, transitive ones included.
/// </summary>
/// <remarks>
/// A lockfile's <c>contentHash</c> is computed over the package without its signature file, so it
/// never equals the hash of the <c>.nupkg</c> the registry serves. flock takes the registry's
/// published hash instead, which is what the gate verifies every download against.
/// </remarks>
internal static class PackagesLockReader
{
    private const string Hint = "Upload a packages.lock.json: set <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile> in your project and run dotnet restore.";

    public static Lockfile Read(string content)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(content) as JsonObject ?? throw new InvalidLockfileException($"The lockfile isn't a JSON object. {Hint}");
        }
        catch (JsonException ex)
        {
            throw new InvalidLockfileException($"The lockfile isn't valid JSON. {Hint}", ex);
        }

        var version = root["version"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        if (version is not (1 or 2) || root["dependencies"] is not JsonObject frameworks)
        {
            throw new InvalidLockfileException($"That isn't a NuGet lockfile flock reads (version 1 or 2). {Hint}");
        }

        var packages = new Dictionary<(string, string), LockedPackage>();
        var skipped = new List<string>();
        foreach (var (framework, node) in frameworks)
        {
            if (node is not JsonObject dependencies)
            {
                continue;
            }

            foreach (var (name, entry) in dependencies)
            {
                var type = entry?["type"]?.GetValue<string>();
                if (string.Equals(type, "Project", StringComparison.OrdinalIgnoreCase))
                {
                    if (!skipped.Any(s => s.StartsWith(name + ":", StringComparison.Ordinal)))
                    {
                        skipped.Add($"{name}: a project reference, not a package from the registry.");
                    }

                    continue;
                }

                var resolved = NuGetVersion.TryNormalize(entry?["resolved"]?.GetValue<string>());
                if (resolved is null || !NuGetRequestParser.IsValidId(name))
                {
                    skipped.Add($"{name} ({framework}): no resolved version flock can read.");
                    continue;
                }

                var id = name.ToLowerInvariant();
                var direct = string.Equals(type, "Direct", StringComparison.OrdinalIgnoreCase);
                var key = (id, resolved);
                packages[key] = packages.TryGetValue(key, out var seen)
                    ? seen with { Direct = seen.Direct || direct }
                    : new LockedPackage(id, resolved, null, direct, Development: false);
            }
        }

        return new Lockfile([.. packages.Values], skipped);
    }
}
