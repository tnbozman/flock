using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Providers.Sdk;

namespace Flock.Providers.PyPI;

/// <summary>
/// Writes the flock's view of a project page: only approved releases, with only the files approved
/// for each, and every file link pointing back through the gate.
/// </summary>
internal static class PyPIMetadataWriter
{
    public const string Json = "application/vnd.pypi.simple.v1+json";
    public const string Html = "application/vnd.pypi.simple.v1+html";

    public sealed record Result(IReadOnlyList<DistributionFile> Files, IReadOnlyList<string> Versions, IReadOnlyList<string> MissingUpstream, IReadOnlyList<string> Mismatched);

    /// <summary>Which files the flock serves for <paramref name="approved"/>, and which approved releases are lost or changed.</summary>
    public static Result Filter(PyPIProject project, IReadOnlyCollection<ApprovedVersion> approved)
    {
        var files = new List<DistributionFile>();
        var versions = new List<string>();
        var missing = new List<string>();
        var mismatched = new List<string>();
        foreach (var version in approved)
        {
            var release = project.Release(version.Version);
            if (release is null || PyPIProject.IsYanked(release))
            {
                // Deleted or yanked upstream: a lost sheep.
                missing.Add(version.Version);
                continue;
            }

            if (PyPIProject.ApprovedFiles(release, version.Integrity) is not { } served)
            {
                mismatched.Add(version.Version);
                continue;
            }

            files.AddRange(served);
            versions.Add(version.Version);
        }

        missing.Sort(StringComparer.Ordinal);
        mismatched.Sort(StringComparer.Ordinal);
        var order = project.Versions.Select((v, i) => (v, i)).ToDictionary(x => x.v, x => x.i, StringComparer.OrdinalIgnoreCase);
        versions.Sort((a, b) => order.GetValueOrDefault(a).CompareTo(order.GetValueOrDefault(b)));
        return new Result(files, versions, missing, mismatched);
    }

    /// <summary>A PEP 691 JSON page (API version 1.1, with the version list of PEP 700).</summary>
    public static byte[] WriteJson(string name, Result result, Uri gate)
    {
        var page = new JsonObject
        {
            ["meta"] = new JsonObject { ["api-version"] = "1.1" },
            ["name"] = name,
            ["files"] = new JsonArray([.. result.Files.Select(f => (JsonNode)File(name, f, gate))]),
            ["versions"] = new JsonArray([.. result.Versions.Select(v => (JsonNode)JsonValue.Create(v))]),
        };
        return JsonSerializer.SerializeToUtf8Bytes(page);
    }

    /// <summary>A PEP 503 HTML page, for clients that don't ask for JSON.</summary>
    public static byte[] WriteHtml(string name, Result result, Uri gate)
    {
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html>\n<head>\n<meta name=\"pypi:repository-version\" content=\"1.1\">\n");
        html.Append("<title>Links for ").Append(WebUtility.HtmlEncode(name)).Append("</title>\n</head>\n<body>\n<h1>Links for ")
            .Append(WebUtility.HtmlEncode(name)).Append("</h1>\n");
        foreach (var file in result.Files)
        {
            html.Append("<a href=\"").Append(WebUtility.HtmlEncode(Link(name, file, gate) + "#sha256=" + file.Sha256)).Append('"');
            if (file.RequiresPython is { } requires)
            {
                html.Append(" data-requires-python=\"").Append(WebUtility.HtmlEncode(requires)).Append('"');
            }

            if (file.Yanked is { } yanked)
            {
                html.Append(" data-yanked=\"").Append(WebUtility.HtmlEncode(yanked)).Append('"');
            }

            html.Append('>').Append(WebUtility.HtmlEncode(file.FileName)).Append("</a><br />\n");
        }

        html.Append("</body>\n</html>\n");
        return Encoding.UTF8.GetBytes(html.ToString());
    }

    private static JsonObject File(string name, DistributionFile file, Uri gate)
    {
        var entry = new JsonObject
        {
            ["filename"] = file.FileName,
            ["url"] = Link(name, file, gate),
            ["hashes"] = new JsonObject { ["sha256"] = file.Sha256 },
        };
        if (file.RequiresPython is { } requires)
        {
            entry["requires-python"] = requires;
        }

        // Core metadata files (PEP 658) aren't served through the gate, so clients read the wheel itself.
        entry["core-metadata"] = false;
        entry["yanked"] = file.Yanked is { } reason ? (reason.Length > 0 ? reason : true) : false;
        if (file.Size is { } size)
        {
            entry["size"] = size;
        }

        if (file.Source["upload-time"]?.DeepClone() is { } uploaded)
        {
            entry["upload-time"] = uploaded;
        }

        return entry;
    }

    private static string Link(string name, DistributionFile file, Uri gate) =>
        new Uri(gate, PyPIRequestParser.FilePath(name, file.Version, file.FileName)).ToString();
}
