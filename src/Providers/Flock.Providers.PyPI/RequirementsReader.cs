using System.Text.RegularExpressions;
using Flock.Providers.Sdk;

namespace Flock.Providers.PyPI;

/// <summary>
/// Reads a fully pinned requirements file, the lockfile pip understands: what <c>pip-compile
/// --generate-hashes</c>, <c>uv pip compile --generate-hashes</c>, <c>uv export</c> and
/// <c>poetry export</c> write. Every requirement must be pinned with <c>==</c>; <c>--hash</c> options
/// become the release's digest (<see cref="PyPIProject.Digest"/>).
/// </summary>
internal static partial class RequirementsReader
{
    private const string Advice = "Compile it with pip-compile --generate-hashes or uv pip compile --generate-hashes, and upload the result.";

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)\s*(?:\[[^\]]*\])?\s*(?<spec>[^;]*?)\s*(?:;.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Requirement();

    [GeneratedRegex(@"^===?\s*(?<version>[A-Za-z0-9!+._-]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Pinned();

    [GeneratedRegex(@"--hash[=\s]+(?<algorithm>[a-z0-9]+):(?<digest>[0-9a-fA-F]+)", RegexOptions.CultureInvariant)]
    private static partial Regex HashOption();

    private static readonly string[] IgnoredOptions =
    [
        "-i", "--index-url", "--extra-index-url", "--no-index", "-f", "--find-links", "--trusted-host", "--pre",
        "--no-binary", "--only-binary", "--prefer-binary", "--require-hashes", "--use-feature", "-c", "--constraint",
    ];

    private sealed class Entry(string name, string version)
    {
        public string Name { get; } = name;

        public string Version { get; } = version;

        public HashSet<string> Sha256 { get; } = new(StringComparer.Ordinal);

        public bool OtherHashes { get; set; }

        public List<string> Via { get; } = [];
    }

    public static Lockfile Read(string content)
    {
        var trimmed = content.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            throw new InvalidLockfileException($"That looks like JSON or TOML, not a requirements file. {Advice}");
        }

        var entries = new Dictionary<(string, string), Entry>();
        var skipped = new List<string>();
        Entry? last = null;
        var inVia = false;
        foreach (var line in LogicalLines(content))
        {
            var text = line.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (text.StartsWith('#'))
            {
                // pip-compile's annotations: "# via x" or "# via" then "#   x" lines.
                var comment = text.TrimStart('#').Trim();
                if (comment.StartsWith("via", StringComparison.Ordinal))
                {
                    inVia = true;
                    var rest = comment[3..].Trim();
                    if (rest.Length > 0)
                    {
                        last?.Via.Add(rest);
                    }
                }
                else if (inVia && line.TrimStart('#').StartsWith("   ", StringComparison.Ordinal) && comment.Length > 0)
                {
                    last?.Via.Add(comment);
                }
                else
                {
                    inVia = false;
                }

                continue;
            }

            inVia = false;
            var code = StripComment(text);
            if (code.StartsWith('-'))
            {
                Option(code, skipped);
                last = null;
                continue;
            }

            if (code.Contains("://", StringComparison.Ordinal) || code.StartsWith('.') || code.StartsWith('/') || code.Contains(" @ ", StringComparison.Ordinal) || (code.Contains('@', StringComparison.Ordinal) && !code.Contains("==", StringComparison.Ordinal)))
            {
                skipped.Add($"{code}: not from the package index (a URL or local path).");
                last = null;
                continue;
            }

            var hashes = HashOption().Matches(code);
            var requirement = HashOption().Replace(code, string.Empty).Trim();
            var match = Requirement().Match(requirement);
            if (!match.Success)
            {
                throw new InvalidLockfileException($"'{requirement}' isn't a requirement flock can read. {Advice}");
            }

            var name = match.Groups["name"].Value;
            var pinned = Pinned().Match(match.Groups["spec"].Value.Trim());
            if (!PyPINames.IsValid(name) || !pinned.Success || pinned.Groups["version"].Value.Contains('*', StringComparison.Ordinal))
            {
                throw new InvalidLockfileException($"'{requirement}' isn't pinned to one version with ==, so it isn't a lockfile. {Advice}");
            }

            var key = (PyPINames.Normalize(name), pinned.Groups["version"].Value);
            if (!entries.TryGetValue(key, out var entry))
            {
                entries[key] = entry = new Entry(key.Item1, key.Item2);
            }

            foreach (Match hash in hashes)
            {
                if (hash.Groups["algorithm"].Value == "sha256" && hash.Groups["digest"].Value.Length == 64)
                {
                    entry.Sha256.Add(hash.Groups["digest"].Value.ToLowerInvariant());
                }
                else
                {
                    entry.OtherHashes = true;
                }
            }

            last = entry;
        }

        var names = entries.Values.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var annotated = entries.Values.Any(e => e.Via.Count > 0);
        var packages = entries.Values
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ThenBy(e => e.Version, StringComparer.Ordinal)
            .Select(e => new LockedPackage(
                e.Name,
                e.Version,
                e.Sha256.Count > 0 ? PyPIProject.Digest(e.Sha256) : null,
                Direct: !annotated || e.Via.Any(v => !names.Contains(PyPINames.Normalize(v.Split(' ')[0]))),
                Development: false))
            .ToList();
        return new Lockfile(packages, skipped);
    }

    private static void Option(string code, List<string> skipped)
    {
        var option = code.Split([' ', '='], 2)[0];
        if (option is "-e" or "--editable")
        {
            skipped.Add($"{code}: an editable install, not from the package index.");
        }
        else if (option is "-r" or "--requirement")
        {
            skipped.Add($"{code}: another requirements file, which flock doesn't follow. Upload one compiled file.");
        }
        else if (!IgnoredOptions.Contains(option, StringComparer.Ordinal))
        {
            skipped.Add($"{code}: an option flock doesn't use.");
        }
    }

    /// <summary>Lines with backslash continuations joined, as pip reads them.</summary>
    private static IEnumerable<string> LogicalLines(string content)
    {
        var current = string.Empty;
        foreach (var raw in content.ReplaceLineEndings("\n").Split('\n'))
        {
            if (raw.TrimEnd().EndsWith('\\') && !raw.TrimStart().StartsWith('#'))
            {
                current += raw.TrimEnd()[..^1] + " ";
                continue;
            }

            yield return current + raw;
            current = string.Empty;
        }

        if (current.Length > 0)
        {
            yield return current;
        }
    }

    private static string StripComment(string text)
    {
        var hash = text.IndexOf(" #", StringComparison.Ordinal);
        return (hash >= 0 ? text[..hash] : text).Trim();
    }
}
