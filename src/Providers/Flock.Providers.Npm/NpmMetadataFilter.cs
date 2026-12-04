using System.Text.Json.Nodes;
using Flock.Providers.Sdk;

namespace Flock.Providers.Npm;

/// <summary>Turns an upstream packument into the flock's view of it.</summary>
internal static class NpmMetadataFilter
{
    public sealed record Result(JsonObject Document, IReadOnlyList<string> MissingUpstream, IReadOnlyList<string> Mismatched, IReadOnlyDictionary<string, string> Deprecated);

    /// <summary>
    /// Keeps only approved versions whose upstream integrity still matches the approved hash,
    /// points their tarballs at <paramref name="tarballBase"/>, and keeps dist-tags and times
    /// consistent with what's left.
    /// </summary>
    public static Result Filter(JsonObject packument, IReadOnlyCollection<ApprovedVersion> approved, Uri tarballBase)
    {
        var upstreamVersions = packument["versions"] as JsonObject ?? throw new UpstreamException(UpstreamFailure.Invalid, "The packument has no versions.");
        var approvedByVersion = approved.ToDictionary(a => a.Version, a => a.Integrity, StringComparer.Ordinal);
        var kept = new JsonObject();
        var missing = new List<string>();
        var mismatched = new List<string>();
        var deprecated = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var (version, integrity) in approvedByVersion)
        {
            if (upstreamVersions[version] is not JsonObject manifest)
            {
                missing.Add(version);
                continue;
            }

            var dist = manifest["dist"] as JsonObject;
            var upstream = Integrity.Strongest(dist?["integrity"]?.GetValue<string>());
            if (dist is null || upstream is null || !upstream.Equals(integrity))
            {
                mismatched.Add(version);
                continue;
            }

            if (manifest["deprecated"] is JsonValue message && message.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
            {
                deprecated[version] = text.Trim();
            }

            var copy = (JsonObject)manifest.DeepClone();
            var file = new Uri(dist["tarball"]!.GetValue<string>()).Segments[^1];
            ((JsonObject)copy["dist"]!)["tarball"] = new Uri(tarballBase, $"{packument["name"]!.GetValue<string>()}/-/{file}").ToString();
            kept[version] = copy;
        }

        var result = (JsonObject)packument.DeepClone();
        result["versions"] = kept;
        result["dist-tags"] = DistTags(packument["dist-tags"] as JsonObject, kept);
        if (result["time"] is JsonObject time)
        {
            foreach (var key in time.Select(t => t.Key).ToList())
            {
                if (key is not ("created" or "modified") && !kept.ContainsKey(key))
                {
                    time.Remove(key);
                }
            }
        }

        missing.Sort(StringComparer.Ordinal);
        mismatched.Sort(StringComparer.Ordinal);
        return new Result(result, missing, mismatched, deprecated);
    }

    private static JsonObject DistTags(JsonObject? upstream, JsonObject kept)
    {
        var tags = new JsonObject();
        foreach (var (tag, value) in upstream ?? [])
        {
            if (value?.GetValue<string>() is { } version && kept.ContainsKey(version))
            {
                tags[tag] = version;
            }
        }

        // npm installs "latest" by default, so it always points at an approved version when there is one.
        if (!tags.ContainsKey("latest") && Latest(kept.Select(v => v.Key)) is { } latest)
        {
            tags["latest"] = latest;
        }

        return tags;
    }

    private static string? Latest(IEnumerable<string> versions)
    {
        var parsed = versions.Select(v => (Text: v, Version: SemanticVersion.TryParse(v))).Where(v => v.Version is not null).ToList();
        var pool = parsed.Any(v => !v.Version!.IsPrerelease) ? parsed.Where(v => !v.Version!.IsPrerelease) : parsed;
        return pool.OrderByDescending(v => v.Version).Select(v => v.Text).FirstOrDefault();
    }
}
