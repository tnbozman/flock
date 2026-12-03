using System.Text.RegularExpressions;
using Flock.Providers.Sdk;

namespace Flock.Providers.Npm;

/// <summary>Reads npm registry paths: <c>name</c>, <c>@scope/name</c>, <c>name/version</c> and <c>name/-/name-1.0.0.tgz</c>.</summary>
internal static partial class NpmRequestParser
{
    [GeneratedRegex("^(@[a-z0-9-~][a-z0-9-._~]*/)?[a-z0-9-~][a-z0-9-._~]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    public static PackageRequest Parse(string path)
    {
        // npm writes scoped names as @scope%2fname; the server leaves %2F encoded.
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(path.Trim('/'));
        }
        catch (UriFormatException)
        {
            return new UnsupportedRequest("The path isn't valid.");
        }

        var segments = decoded.Split('/');
        if (segments[0].Length == 0 || segments[0] == "-")
        {
            return new UnsupportedRequest("flock serves package metadata and tarballs only, not search, audit or publishing.");
        }

        var scoped = segments[0].StartsWith('@');
        if (scoped && segments.Length < 2)
        {
            return new UnsupportedRequest("A scoped package needs a name after its scope.");
        }

        var name = scoped ? $"{segments[0]}/{segments[1]}" : segments[0];
        if (!PackageName().IsMatch(name) || name.Length > 214)
        {
            return new UnsupportedRequest($"'{name}' isn't a valid npm package name.");
        }

        var rest = segments.AsSpan(scoped ? 2 : 1);
        switch (rest.Length)
        {
            case 0:
                return new MetadataRequest(name);
            case 1 when rest[0].Length > 0:
                return new MetadataRequest(name, rest[0]);
            case 2 when rest[0] == "-":
                var file = rest[1];
                var unscoped = scoped ? name[(name.IndexOf('/', StringComparison.Ordinal) + 1)..] : name;
                var prefix = unscoped + "-";
                if (file.StartsWith(prefix, StringComparison.Ordinal) && file.EndsWith(".tgz", StringComparison.Ordinal)
                    && file.Length > prefix.Length + 4)
                {
                    return new ArtifactRequest(name, file[prefix.Length..^4], file);
                }

                return new UnsupportedRequest($"'{file}' isn't a tarball of {name}.");
            default:
                return new UnsupportedRequest("flock serves package metadata and tarballs only.");
        }
    }

    /// <summary>The name as it goes in an upstream URL: <c>@scope%2fname</c> for scoped packages.</summary>
    public static string ForUrl(string name) => name.Replace("/", "%2f", StringComparison.Ordinal);
}
