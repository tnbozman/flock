using Flock.Providers.Sdk;

namespace Flock.Providers.Oci;

/// <summary>
/// Reads the OCI Distribution API's pull requests, relative to <c>/v2/oci/</c> (or <c>/oci/</c>):
/// <c>{name}/manifests/{reference}</c> and <c>{name}/blobs/{digest}</c>. Pushes, tag lists, catalog
/// and referrers aren't served: flock governs pulls, and only by approved content.
/// </summary>
internal static class OciRequestParser
{
    public static PackageRequest Parse(string path, IReadOnlyDictionary<string, OciRegistry> registries)
    {
        path = path.Trim('/');
        if (path.Contains("/blobs/uploads", StringComparison.Ordinal) || path.EndsWith("/blobs/uploads", StringComparison.Ordinal))
        {
            return new UnsupportedRequest("flock serves pulls only; push images to their own registry.");
        }

        if (path.EndsWith("/tags/list", StringComparison.Ordinal) || path == "_catalog" || path.Contains("/referrers/", StringComparison.Ordinal))
        {
            return new UnsupportedRequest("flock doesn't list tags or repositories: pull an approved image by its digest, or by a tag that points at an approved digest.");
        }

        foreach (var (marker, kind) in new[] { ("/manifests/", ContentKind.Manifest), ("/blobs/", ContentKind.Blob) })
        {
            var at = path.LastIndexOf(marker, StringComparison.Ordinal);
            if (at <= 0)
            {
                continue;
            }

            var name = path[..at];
            var reference = path[(at + marker.Length)..];
            var valid = kind == ContentKind.Blob ? OciNames.IsDigest(reference) : OciNames.IsDigest(reference) || OciNames.IsTag(reference);
            if (!valid)
            {
                return new UnsupportedRequest($"'{reference}' isn't a {(kind == ContentKind.Blob ? "digest" : "digest or tag")}.");
            }

            if (!OciNames.TryParse(name, registries, out var image))
            {
                return new UnsupportedRequest(
                    $"'{name}' doesn't start with a registry flock reads from ({string.Join(", ", registries.Keys.Order(StringComparer.Ordinal))}). Name images in full, such as docker.io/library/alpine.");
            }

            return new ContentRequest(image.ToString(), reference, kind);
        }

        return new UnsupportedRequest("flock serves image manifests and blobs only.");
    }
}
