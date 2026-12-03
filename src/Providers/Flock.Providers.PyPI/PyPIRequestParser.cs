using Flock.Providers.Sdk;

namespace Flock.Providers.PyPI;

/// <summary>
/// Reads the gate's PyPI paths: <c>simple/&lt;project&gt;/</c> (the Simple Repository API page for
/// one project) and <c>files/&lt;project&gt;/&lt;version&gt;/&lt;file&gt;</c> (one distribution file).
/// </summary>
internal static class PyPIRequestParser
{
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
            case ["simple"] or ["simple", ""]:
                return new UnsupportedRequest("flock doesn't list every project. Ask for one: /pypi/simple/<project>/.");
            case ["simple", var project]:
                return PyPINames.IsValid(project)
                    ? new MetadataRequest(PyPINames.Normalize(project))
                    : new UnsupportedRequest($"'{project}' isn't a valid Python project name.");
            case ["files", var project, var version, var file]:
                if (!PyPINames.IsValid(project) || version.Length is 0 or > 128 || !PyPIProject.IsDistribution(file))
                {
                    return new UnsupportedRequest($"'{file}' isn't a distribution file flock serves.");
                }

                return new ArtifactRequest(PyPINames.Normalize(project), version, file);
            default:
                return new UnsupportedRequest("flock serves the Simple Repository API (/pypi/simple/<project>/) and distribution files only, not uploads or search.");
        }
    }

    /// <summary>Where the gate serves a file: <c>files/&lt;project&gt;/&lt;version&gt;/&lt;file&gt;</c>.</summary>
    public static string FilePath(string project, string version, string file) =>
        $"files/{Uri.EscapeDataString(project)}/{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(file)}";
}
