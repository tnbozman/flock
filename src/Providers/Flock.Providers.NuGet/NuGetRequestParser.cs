using Flock.Providers.Sdk;

namespace Flock.Providers.NuGet;

/// <summary>
/// Reads the gate's NuGet paths: <c>v3/index.json</c> (the service index),
/// <c>v3-flatcontainer/&lt;id&gt;/index.json</c> (a package's versions) and
/// <c>v3-flatcontainer/&lt;id&gt;/&lt;version&gt;/&lt;id&gt;.&lt;version&gt;.nupkg</c> (one package).
/// </summary>
internal static class NuGetRequestParser
{
    public const string ServiceIndex = "v3/index.json";
    public const string FlatContainer = "v3-flatcontainer/";

    public static PackageRequest Parse(string path)
    {
        string[] segments;
        try
        {
            segments = path.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
        }
        catch (UriFormatException)
        {
            return new UnsupportedRequest("The path isn't valid.");
        }

        switch (segments)
        {
            case ["v3", "index.json"]:
                return new DocumentRequest(ServiceIndex);
            case ["v3-flatcontainer", var id, "index.json"]:
                return IsValidId(id)
                    ? new MetadataRequest(id.ToLowerInvariant())
                    : new UnsupportedRequest($"'{id}' isn't a valid NuGet package id.");
            case ["v3-flatcontainer", var id, var version, var file]:
                var normalised = NuGetVersion.TryNormalize(version);
                var lower = id.ToLowerInvariant();
                if (!IsValidId(id) || normalised is null || !string.Equals(file, $"{lower}.{normalised}.nupkg", StringComparison.OrdinalIgnoreCase))
                {
                    return new UnsupportedRequest($"'{file}' isn't a package flock serves. flock serves .nupkg files only, at v3-flatcontainer/<id>/<version>/<id>.<version>.nupkg.");
                }

                return new ArtifactRequest(lower, normalised, $"{lower}.{normalised}.nupkg");
            default:
                return new UnsupportedRequest("flock serves NuGet's service index (/nuget/v3/index.json) and package base address only, not search, push or the v2 API.");
        }
    }

    /// <summary>Where the gate serves a package: <c>v3-flatcontainer/&lt;id&gt;/&lt;version&gt;/&lt;id&gt;.&lt;version&gt;.nupkg</c>.</summary>
    public static string PackagePath(string id, string version) =>
        $"{FlatContainer}{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(id)}.{Uri.EscapeDataString(version)}.nupkg";

    /// <summary>NuGet ids: letters, digits, dots, dashes and underscores, up to 100 characters.</summary>
    public static bool IsValidId(string id) =>
        id.Length is > 0 and <= 100
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
        && char.IsAsciiLetterOrDigit(id[0])
        && !id.Contains("..", StringComparison.Ordinal);
}
