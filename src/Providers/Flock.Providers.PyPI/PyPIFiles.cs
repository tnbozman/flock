using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;

namespace Flock.Providers.PyPI;

/// <summary>One distribution file of a release, as the Simple Repository API (PEP 691) lists it.</summary>
internal sealed record DistributionFile(
    string FileName,
    string Version,
    Uri Url,
    string Sha256,
    string? RequiresPython,
    string? Yanked,
    long? Size,
    DateTimeOffset? UploadedAt,
    bool HasProvenance,
    JsonObject Source)
{
    public bool IsWheel => FileName.EndsWith(".whl", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A project's page from the Simple Repository API, grouped into releases. A release is several
/// files (an sdist and wheels), so flock approves it at a digest of their sha256 hashes: see
/// <see cref="Digest"/>.
/// </summary>
internal sealed class PyPIProject
{
    private static readonly string[] SdistExtensions = [".tar.gz", ".zip", ".tar.bz2", ".tgz", ".tar.xz"];

    private PyPIProject(string name, JsonObject page, IReadOnlyList<string> versions, IReadOnlyDictionary<string, IReadOnlyList<DistributionFile>> releases)
    {
        Name = name;
        Page = page;
        Versions = versions;
        Releases = releases;
    }

    public string Name { get; }

    /// <summary>The upstream page as it came, for copying fields flock doesn't change.</summary>
    public JsonObject Page { get; }

    /// <summary>
    /// What upstream's project status (PEP 792) says when the project is no longer supported, such as
    /// <c>deprecated: Use foo instead.</c>; null for an active project, or an index that doesn't say.
    /// </summary>
    public string? Unsupported => Page["project-status"]?["status"] is JsonValue status && status.TryGetValue<string>(out var value)
        ? (value.ToLowerInvariant(), Text(Page["project-status"]?["reason"])) switch
        {
            ("deprecated", var reason) => $"deprecated: {reason ?? "its maintainers no longer recommend it"}",
            ("archived", var reason) => $"archived: {reason ?? "its maintainers will publish no more releases"}",
            ("quarantined", var reason) => $"quarantined: {reason ?? "the package index has quarantined it"}",
            _ => null,
        }
        : null;

    /// <summary>Every version upstream lists (PEP 700), in upstream's order.</summary>
    public IReadOnlyList<string> Versions { get; }

    /// <summary>Each version's files that carry a sha256 hash. Files without one are never served.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<DistributionFile>> Releases { get; }

    /// <summary>Reads a PEP 691 JSON page. Relative file URLs are resolved against <paramref name="pageUrl"/>.</summary>
    public static PyPIProject Read(string name, JsonObject page, Uri pageUrl)
    {
        if (page["files"] is not JsonArray files)
        {
            throw new UpstreamException(UpstreamFailure.Invalid, $"The package index's page for {name} has no files.");
        }

        var listed = (page["versions"] as JsonArray ?? [])
            .Select(v => v is JsonValue value && value.TryGetValue<string>(out var text) ? text : null)
            .OfType<string>()
            .ToList();
        var releases = new Dictionary<string, List<DistributionFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.OfType<JsonObject>())
        {
            var fileName = Text(file["filename"]);
            var url = Text(file["url"]);
            var sha256 = Text(file["hashes"]?["sha256"])?.ToLowerInvariant();
            if (fileName is null || url is null || sha256 is not { Length: 64 } || !IsHex(sha256) || !Uri.TryCreate(pageUrl, url, out var absolute))
            {
                continue;
            }

            var version = VersionOf(fileName, listed);
            if (version is null)
            {
                continue;
            }

            if (!releases.TryGetValue(version, out var release))
            {
                releases[version] = release = [];
            }

            release.Add(new DistributionFile(
                fileName,
                version,
                absolute,
                sha256,
                Text(file["requires-python"]),
                Yanked(file["yanked"]),
                file["size"] is JsonValue size && size.TryGetValue<long>(out var bytes) ? bytes : null,
                DateTimeOffset.TryParse(Text(file["upload-time"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null,
                file["provenance"] is JsonValue provenance && provenance.TryGetValue<string>(out var p) && p.Length > 0,
                file));
        }

        // Pages from indexes older than API 1.1 have no version list; the files say which there are.
        var versions = listed.Count > 0 ? listed : [.. releases.Keys];
        return new PyPIProject(name, page, versions, releases.ToDictionary(r => r.Key, r => (IReadOnlyList<DistributionFile>)r.Value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The version's files, or null when upstream has none for it.</summary>
    public IReadOnlyList<DistributionFile>? Release(string version) =>
        Releases.TryGetValue(version, out var files) && files.Count > 0 ? files : null;

    /// <summary>True when every file of the release is yanked (PEP 592): the release has been withdrawn.</summary>
    public static bool IsYanked(IReadOnlyList<DistributionFile> files) => files.All(f => f.Yanked is not null);

    /// <summary>
    /// The hash flock records for a release: sha256 over its files' sha256 hashes, sorted, one per
    /// line in lower-case hex. A hashed requirements file gives the same digest from its
    /// <c>--hash</c> options, so a lockfile and upstream can be compared without file names.
    /// </summary>
    public static Integrity Digest(IEnumerable<string> sha256Hashes)
    {
        var lines = string.Concat(sha256Hashes.Select(h => h.ToLowerInvariant()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(h => h + "\n"));
        return Integrity.FromDigest("sha256", SHA256.HashData(Encoding.ASCII.GetBytes(lines)));
    }

    /// <summary>
    /// The files that were approved under <paramref name="approved"/>: all of the release's files, or,
    /// when upstream has added files since, those uploaded up to the approval. Files added later aren't
    /// served until someone asks for them. Null when no such set matches: upstream changed or removed
    /// a file flock approved.
    /// </summary>
    public static IReadOnlyList<DistributionFile>? ApprovedFiles(IReadOnlyList<DistributionFile> files, Integrity approved)
    {
        var ordered = files
            .OrderBy(f => f.UploadedAt ?? DateTimeOffset.MinValue)
            .ThenBy(f => f.FileName, StringComparer.Ordinal)
            .ToList();
        for (var count = ordered.Count; count > 0; count--)
        {
            // Files uploaded in the same instant are approved together or not at all.
            if (count < ordered.Count && ordered[count].UploadedAt == ordered[count - 1].UploadedAt)
            {
                continue;
            }

            var prefix = ordered.Take(count).ToList();
            if (Digest(prefix.Select(f => f.Sha256)).Equals(approved))
            {
                return prefix;
            }
        }

        return null;
    }

    /// <summary>
    /// The file to compare a release by: its sdist, which holds the code that runs at install (<c>setup.py</c>),
    /// or else its most portable wheel. The same choice for every release, so two releases compare like for like.
    /// Null when it has neither in a form flock reads (gzipped tar or zip).
    /// </summary>
    public static DistributionFile? ArchiveToCompare(IReadOnlyList<DistributionFile> files) =>
        files.Where(f => f.Yanked is null && (f.FileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || f.FileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) || (f.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !f.IsWheel)))
            .OrderBy(f => f.FileName, StringComparer.Ordinal)
            .FirstOrDefault()
        ?? files.Where(f => f.Yanked is null && f.IsWheel)
            .OrderBy(f => f.FileName.Contains("-none-any.whl", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(f => f.FileName, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <summary>True for the kinds of distribution file pip installs from: wheels, sdists and eggs.</summary>
    public static bool IsDistribution(string fileName) =>
        fileName.Length is > 0 and <= 255
        && !fileName.Contains('/', StringComparison.Ordinal) && !fileName.Contains('\\', StringComparison.Ordinal)
        && (fileName.EndsWith(".whl", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".egg", StringComparison.OrdinalIgnoreCase)
            || SdistExtensions.Any(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Which version a file belongs to. Wheel and egg names put it second (<c>name-1.0-py3-none-any.whl</c>);
    /// sdist names end with it, after a name that may itself hold dashes, so the listed versions decide.
    /// </summary>
    internal static string? VersionOf(string fileName, IReadOnlyList<string> versions)
    {
        if (!IsDistribution(fileName))
        {
            return null;
        }

        if (fileName.EndsWith(".whl", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".egg", StringComparison.OrdinalIgnoreCase))
        {
            var parts = fileName[..^4].Split('-');
            return parts.Length >= 2 ? Listed(parts[1].Replace('_', '-'), versions) ?? parts[1] : null;
        }

        var stem = SdistExtensions.Where(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase)).Select(e => fileName[..^e.Length]).First();
        var match = versions
            .Where(v => stem.EndsWith("-" + v, StringComparison.OrdinalIgnoreCase))
            .MaxBy(v => v.Length);
        if (match is not null)
        {
            return match;
        }

        var dash = stem.LastIndexOf('-');
        return dash > 0 && dash < stem.Length - 1 ? stem[(dash + 1)..] : null;
    }

    private static string? Listed(string version, IReadOnlyList<string> versions) =>
        versions.FirstOrDefault(v => string.Equals(v, version, StringComparison.OrdinalIgnoreCase))
        ?? (Pep440Version.TryParse(version) is { } parsed ? versions.FirstOrDefault(v => Pep440Version.TryParse(v) is { } other && other.CompareTo(parsed) == 0) : null);

    private static string? Yanked(JsonNode? node) => node switch
    {
        JsonValue value when value.TryGetValue<bool>(out var yanked) => yanked ? string.Empty : null,
        JsonValue value when value.TryGetValue<string>(out var reason) => reason.Trim(),
        _ => null,
    };

    private static bool IsHex(string text) => text.All(char.IsAsciiHexDigit);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
