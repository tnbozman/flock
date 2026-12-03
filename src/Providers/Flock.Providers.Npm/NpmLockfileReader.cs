using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;

namespace Flock.Providers.Npm;

/// <summary>Reads <c>package-lock.json</c> (lockfile v2 and v3, written by npm 7 and later).</summary>
internal static class NpmLockfileReader
{
    private const string Modules = "node_modules/";

    public static Lockfile Read(string content)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(content) as JsonObject
                ?? throw new InvalidLockfileException("A package-lock.json is a JSON object. Upload the file npm wrote next to package.json.");
        }
        catch (JsonException ex)
        {
            throw new InvalidLockfileException("That isn't valid JSON. Upload the package-lock.json npm wrote next to package.json.", ex);
        }

        var version = root["lockfileVersion"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : 0;
        if (version < 2)
        {
            throw new InvalidLockfileException(
                "This is a lockfile v1 (npm 6 or older), which doesn't list the full tree. Run npm install with npm 7 or later and upload the new package-lock.json.");
        }

        if (root["packages"] is not JsonObject packages)
        {
            throw new InvalidLockfileException("The lockfile has no \"packages\" section. Upload the package-lock.json npm wrote, not package.json.");
        }

        var direct = DirectDependencies(packages[""] as JsonObject);
        var found = new SortedDictionary<string, LockedPackage>(StringComparer.Ordinal);
        var skipped = new List<string>();

        foreach (var (path, node) in packages)
        {
            if (path.Length == 0 || node is not JsonObject entry)
            {
                continue;
            }

            var at = path.LastIndexOf(Modules, StringComparison.Ordinal);
            if (at < 0)
            {
                // A workspace's own folder; its dependencies have their own node_modules entries.
                continue;
            }

            var installedAs = path[(at + Modules.Length)..];
            var resolved = entry["resolved"]?.GetValue<string>();
            if (entry["link"]?.GetValue<bool>() == true)
            {
                skipped.Add($"{installedAs} is a local link ({resolved}), not a registry package.");
                continue;
            }

            if (resolved is not null && !resolved.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !resolved.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                var kind = resolved.StartsWith("git", StringComparison.OrdinalIgnoreCase) ? "a git dependency" : "not from a registry";
                skipped.Add($"{installedAs} is {kind} ({resolved}), so it can't come through flock.");
                continue;
            }

            var name = entry["name"]?.GetValue<string>() ?? installedAs;
            var pinned = entry["version"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(pinned))
            {
                skipped.Add($"{installedAs} has no version in the lockfile.");
                continue;
            }

            var isDirect = at == 0 && direct.Contains(installedAs);
            var development = entry["dev"]?.GetValue<bool>() == true || entry["devOptional"]?.GetValue<bool>() == true;
            var locked = new LockedPackage(name, pinned, Integrity.Strongest(entry["integrity"]?.GetValue<string>()), isDirect, development);

            var key = $"{name}@{pinned}";
            if (found.TryGetValue(key, out var existing))
            {
                // The same version can be installed in several places; it is direct or runtime if any place is.
                locked = existing with
                {
                    Direct = existing.Direct || locked.Direct,
                    Development = existing.Development && locked.Development,
                    Integrity = existing.Integrity ?? locked.Integrity,
                };
            }

            found[key] = locked;
        }

        return new Lockfile([.. found.Values], skipped);
    }

    private static HashSet<string> DirectDependencies(JsonObject? project)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in new[] { "dependencies", "devDependencies", "optionalDependencies", "peerDependencies" })
        {
            if (project?[section] is JsonObject deps)
            {
                foreach (var (name, _) in deps)
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }
}
